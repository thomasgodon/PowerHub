# Epic 2: Modbus lines and meters

| | |
|---|---|
| Date | 2026-12-23 |
| Status | built |
| Needs | epic 1 |

Register facts in this document come from the `power-meter-modbus` skill (the meter:
`references/eastron-sdm120m.md`; the gateway: `references/gateways.md`). The skill was written in
this repository and has since moved to `thomasgodon/claude-skills`
(`plugins/power-meter-modbus/`). Where this document and the skill disagree, the skill is right
and this document is corrected.

## 1. Why

Energy meters on a DIN rail are cheap and accurate, and most of them speak Modbus RTU over RS485:
a two-wire bus that a computer on the network cannot reach by itself. An RS485-to-Ethernet gateway
bridges that. What is missing is something that knows which meters sit behind which gateway, asks
each of them in turn, understands what each model answers, and keeps doing so when a meter is
switched off or a gateway restarts.

That is this epic. It produces no output yet; it produces, for every configured meter, a current
reading and an honest status that the outputs of epics 3 and 4 can rely on.

## 2. Outcome and definition of done

- A user describes their installation in configuration: any number of **lines** (a gateway's host
  and port), and on each line any number of **devices** (a Modbus address, a meter type, a key).
- The hub reads every enabled device at the line's poll interval and holds its latest reading.
- The Eastron SDM120M is supported, with every measurement its protocol document lists.
- A device that does not answer is reported as unavailable and does not stop, or noticeably slow,
  the others. A gateway that is unreachable is retried forever.
- A value the hub does not have is unknown. It is never zero.
- A mistake in the configuration stops the hub at start with a message that names the entry.
- A second meter type can be added without changing polling, configuration or any output.
- No test needs a meter or a gateway.

## 3. Scope

In scope: configuration of lines and devices, validation, the reading model, the driver
abstraction, the SDM120M driver, Modbus TCP, polling, availability, identification.

Out of scope:

- RTU over TCP (transparent gateways) and serial ports. A line has a `Protocol` option so that
  these can be added as new values later.
- Writing to a meter: settings, resets, relay control.
- Other meter types. The design must make them cheap; none is built.
- Discovering meters on a line. Devices are configured, not scanned for.
- Reloading configuration without a restart.

## 4. Terms

| Term | Meaning |
|---|---|
| **Line** | one Modbus TCP endpoint (host and port) and the RS485 bus behind it. One request at a time. |
| **Device** | one meter on a line, identified on the bus by its Modbus address (**unit id**, 1 to 247) |
| **Type** | the meter model, for example `SDM120M`; selects the driver |
| **Driver** | the knowledge of one type: which registers to read and what they mean |
| **Key** | the device's stable name inside the hub, chosen by the user, for example `meter1`. Later the middle of every topic and id, so it never changes casually. |
| **Quantity** | one kind of measured value, for example active power or import active energy |
| **Reading** | the values of one device at one moment |

## 5. Design

### 5.1 Configuration

Section `PowerHubOptions`.

```json
{
  "PowerHubOptions": {
    "Lines": [
      {
        "Name": "line1",
        "Enabled": true,
        "Protocol": "ModbusTcp",
        "Host": "gateway.example.lan",
        "Port": 502,
        "PollInterval": "00:00:01",
        "ResponseTimeout": "00:00:01",
        "OfflineRetryInterval": "00:00:30",
        "Devices": [
          { "Key": "meter1", "Name": "Meter 1", "Type": "SDM120M", "UnitId": 1, "Enabled": true },
          { "Key": "meter2", "Name": "Meter 2", "Type": "SDM120M", "UnitId": 2 }
        ]
      }
    ]
  }
}
```

Line:

| Key | Default | Meaning |
|---|---|---|
| `Name` | required | shown in logs and on the dashboard; unique |
| `Enabled` | `true` | a disabled line is not connected to and its devices do not exist for the outputs |
| `Protocol` | `ModbusTcp` | the only value in this version |
| `Host` | required when enabled | the gateway's host name or address |
| `Port` | `502` | |
| `PollInterval` | `00:00:01` | time from the start of one round over the line's devices to the start of the next |
| `SlowPollInterval` | not set | not set: every value is read every round. Set to more than `PollInterval`: a device's slowly changing values (energy counters, demand values) are read only that often; the same as `PollInterval`, or shorter, is the same as not set |
| `ResponseTimeout` | `00:00:01` | how long to wait for the answer to one request |
| `OfflineRetryInterval` | `00:00:30` | how often a device that has stopped answering is tried again |
| `Devices` | empty | |

Device:

| Key | Default | Meaning |
|---|---|---|
| `Key` | required | lower-case letters, digits and `_`, 1 to 32 characters; unique in the whole hub |
| `Name` | the key | what a person calls the meter |
| `Type` | required | a supported type, compared without regard to case |
| `UnitId` | required | 1 to 247; unique on its line |
| `Enabled` | `true` | a disabled device is not polled and does not exist for the outputs |

Rules:

- The committed `appsettings.json` has `"Lines": []`. With no lines the hub starts, logs one
  warning that nothing is configured, and runs.
- Validation happens once, at start, and reports **every** problem, each naming its entry by
  position and by name: `Lines[0] (line1).Devices[1] (meter2): UnitId 1 is already used by
  meter1`. Then the hub stops with a non-zero exit code. A hub that starts with half its
  configuration would publish half an installation and nobody would notice.
- Disabled lines and devices are validated like enabled ones, except that a disabled line may
  have no host. A typo should surface when it is made, not when the entry is switched on.
- An unknown `Type` is an error that lists the supported types.
- `PollInterval` and `ResponseTimeout` are at least 100 milliseconds; `OfflineRetryInterval` and,
  when it is set, `SlowPollInterval` are longer than zero. A `SlowPollInterval` shorter than
  `PollInterval` is not an error: it means every round, like leaving it out. `Port` is 1 to
  65535; `Protocol` is a supported one.
- The failures are printed one per line, without a stack trace, and the exit code is 1.
- "No lines: one warning" is logged by the polling service (story 5).
- From the environment a list element is addressed by its index:
  `PowerHubOptions__Lines__0__Devices__1__UnitId=2`. Environment values are merged **by index**
  with those from a file, so an installation should configure its lines in one place. The README
  says so and recommends a mounted configuration file for anything beyond one line.

### 5.2 Readings

- A **quantity** is a fixed, named kind of value with one unit. The hub's list of quantities is
  the union of what its drivers offer. This version's list is the SDM120M's (5.4).
- A **reading** is: the device, the moment it was completed, and a value per quantity. A quantity
  the driver offers but could not read is present as *unknown*. A quantity the driver does not
  offer is absent.
- Units are fixed per quantity and the same for every meter type: V, A, W, VA, var, Hz, kWh,
  varh, and none for power factor. A driver converts; nothing after it does.
- A reading is immutable and complete in itself. An output never has to combine two readings.
  Values that are read less often than every round (5.5) are carried in every reading with the
  value from their last read.

Keying values by quantity, rather than giving the reading one property per value, is what lets a
three-phase meter arrive later as more quantities and one more driver. Outputs iterate over what
a device's driver offers and never mention a meter type.

### 5.3 Drivers

A driver is pure: it does no I/O and holds no state.

| A driver states | Used for |
|---|---|
| its type name | the `Type` option |
| manufacturer and model as text | device information in the outputs |
| the quantities it offers | which entities and values exist for a device |
| the register blocks to read: table (input or holding), start address, count, and whether the block is **fast** (every round) or **slow** | the poll |
| how to turn those blocks into values | the reading |
| the identification blocks, and how to turn them into an identity | serial number, model code, firmware |
| the model code it expects, if the meter reports one | a warning when the wrong type is configured |

The line client reads the blocks and hands the driver raw bytes in wire order. The driver decodes.
Because of that split a driver is tested from the bytes in the vendor's document, and a new driver
needs no knowledge of sockets, timeouts or polling.

A block that could not be read is given to the driver as missing; every quantity in it becomes
unknown, and the quantities of the blocks that were read are still delivered.

### 5.4 The Eastron SDM120M

Type name `SDM120M`. Manufacturer `Eastron`, model `SDM120M`. Single phase.

Measurements are input registers (function 04), 32-bit IEEE 754 floats, two registers each,
big-endian with the high word first. Requests must start at an even address and ask for an even
number of registers.

| Quantity | Address (hex) | Unit |
|---|---|---|
| Voltage | `0x0000` | V |
| Current | `0x0006` | A |
| Active power | `0x000C` | W |
| Apparent power | `0x0012` | VA |
| Reactive power | `0x0018` | var |
| Power factor | `0x001E` | none |
| Frequency | `0x0046` | Hz |
| Import active energy | `0x0048` | kWh |
| Export active energy | `0x004A` | kWh |
| Import reactive energy | `0x004C` | kvarh on the meter, varh in the hub |
| Export reactive energy | `0x004E` | kvarh on the meter, varh in the hub |
| Total power demand | `0x0054` | W |
| Maximum total power demand | `0x0056` | W |
| Import power demand | `0x0058` | W |
| Maximum import power demand | `0x005A` | W |
| Export power demand | `0x005C` | W |
| Maximum export power demand | `0x005E` | W |
| Current demand | `0x0102` | A |
| Maximum current demand | `0x0108` | A |
| Total active energy | `0x0156` | kWh |
| Total reactive energy | `0x0158` | kvarh on the meter, varh in the hub |

Four blocks:

| Block | Start | Registers | Quantities | Read |
|---|---|---|---|---|
| A | `0x0000` | 32 | voltage … power factor | fast |
| B | `0x0046` | 26 | frequency … maximum export power demand | slow |
| C | `0x0102` | 8 | current demand, maximum current demand | slow |
| D | `0x0156` | 4 | total active energy, total reactive energy | slow |

Block A holds what changes from second to second. The slow blocks hold counters and averages
that a meter updates slowly by nature, and the mains frequency.

Identification, holding registers (function 03), read when a device is first reached and again
whenever it comes back after being unavailable (the meter may have been replaced). It is read
right after the device's first block was answered, and stored together with that turn's reading:
an absent device costs one timeout, and an output never sees a reading of a device it could not
yet know the identity of. It is attempted once per appearance, not every round; what could not be
read stays unknown.

| Value | Address | Format |
|---|---|---|
| Serial number | `0xFC00` | unsigned 32-bit, 2 registers |
| Meter code | `0xFC02` | 1 register; `0x0020` expected |
| Software version | `0xFC03` | 1 register |

Rules for this driver:

- A float that is not finite (NaN, infinity) is unknown.
- The values are passed on as the meter reports them: no sign is flipped, nothing is derived.
  The one conversion is the unit of the three reactive energies: the meter reports kvarh, the
  hub's unit is varh, so the driver multiplies by 1000 (after widening to double).
- "Total" energy on this meter depends on a meter setting (import, import + export, or
  import − export; the factory setting is import + export). The hub reads and reports it as the
  meter gives it; what it means is explained in the README, which points users to import and
  export for anything they want to add up.
- If identification cannot be read, the device works without an identity. It is not an error.
- If the meter code is read and is not the expected one: one warning naming the device, both
  codes and the configured type. The device is still polled.

### 5.5 Polling a line

One loop per enabled line. Lines are independent: they run concurrently and one line's trouble
never delays another.

One **round**:

1. Make sure the connection is open (5.6).
2. For each enabled device, in configuration order: read its blocks that are due this round (see
   "Fast and slow blocks" below) one after another, decode, store the reading (5.7). If the
   device's identification is due, read it after the first block that was answered (5.4).
3. Wait until `PollInterval` after the start of this round. If the round took longer, start the
   next one at once.

Within a round:

- **One request in flight per line**, always. The loop is the only thing that talks to the line.
- **The first block that times out ends that device's turn.** The remaining blocks are not tried:
  a device that does not answer would otherwise cost one timeout per block.
- **An exception response is an answer.** The device is there; that block's quantities are
  unknown, the other blocks are still read, and the device stays available. The exception is
  logged once per device and block until it goes away.
- A failure of one device is caught and recorded for that device. It never ends the round.

A device that keeps failing:

- After **three consecutive rounds** without an answer it is *unavailable*. One warning.
- From then on it is tried once per `OfflineRetryInterval` instead of every round, so that a meter
  that is switched off costs the line one timeout every 30 seconds rather than every round.
- The first answer makes it available again at once. One information message.
- A device that fails because its **line** is down counts the same three rounds, but the line's
  own warning speaks for all its devices, and when the line is back every device is asked at
  once, whatever its retry interval says.

Fast and slow blocks:

- **By default there is no split: every block of every device, every round** (decision 7i). What
  follows applies to a line whose `SlowPollInterval` is set to more than its `PollInterval`.
- A device's **fast** blocks are read every round. Its **slow** blocks are read once per
  `SlowPollInterval`, and always in the device's first round and in the round it comes back
  after being unavailable.
- **At most one device per round reads its slow blocks**, so that the extra requests are spread
  over the rounds instead of landing in one: the device that has waited longest among those whose
  interval has passed. A device that reads everything (first round, back from unavailable) is
  that round's one. The exception is the hub's very first round, in which every device is new.
- A slow value keeps its last read value in the readings in between. If a slow block fails, its
  quantities become unknown until it is read again, which is at the next slow interval, not the
  next round; the device's problem text names the block in every round until then.
- A round a device misses now and then changes nothing: no reading is stored for it. A device
  that became unavailable loses every value: what it reports after the gap is only what was read
  after the gap.
- With `SlowPollInterval` not set, or no longer than `PollInterval`, there is no split: every
  block, every round.

The reason is time on the wire. The default interval is one second, and a serial line is slow:
at a meter's factory setting of 2400 baud, block A alone takes about a third of a second and all
four blocks about 0.8 seconds, before the meter's and the gateway's own delays. Reading
everything every round would not fit one meter into a second. Reading block A every round does,
and at 9600 baud it fits several.

Rounds that take too long:

- A single round that overruns `PollInterval` is normal (a slow read, a timeout) and is not
  reported.
- When rounds **keep** overrunning (most of the last minute's rounds), the hub logs one warning
  with the typical round duration and the interval, and the advice to raise the line's baud rate
  or the interval. Not again until rounds have fitted for a while. On a serial line the time per
  device is physics (see the skill's timing table), and the user has to be told rather than left
  with values that update slower than configured.

### 5.6 The connection

- Modbus TCP through FluentModbus. The line client is the only class that references the library;
  everything else sees a small interface (read a block of a table from a unit id, get bytes) and
  is tested against a fake.
- Connect lazily, on the first round. Reconnect on failure with back-off: 1, 2, 4 … 30 seconds.
- **After anything but a clean answer the connection is thrown away and a new one is opened for
  the next request.** A clean answer is the registers or an exception response. Two reasons:
  - The library does not compare the transaction number and unit id of a response with those of
    the request. On a connection where a request timed out, the late answer would be taken for
    the answer to the next request, and one meter's values would be published as another's.
    (The library also closes the socket itself when a read times out.)
  - Disconnecting is not enough after a transport failure: the library's connected flag can
    still read true after the socket has died, and every later request would fail on the dead
    socket for ever.
- While the connection is down all of the line's devices fail **without** waiting for a timeout
  each, and count towards "unavailable" as usual.
- A timeout is a property of a device, not of the line: the line is "down" only when the
  connection cannot be opened or breaks, not when a device is silent.
- **A gateway's own exception is not the device's answer.** Exception codes 10 (gateway path
  unavailable) and 11 (gateway target device failed to respond) are how a Modbus TCP gateway
  says that the meter stayed silent. They count as "no answer", not as an exception response.
- An answer of the wrong length is "no answer" too, and replaces the connection.
- Logging is by transition: one warning when a line goes down, one information message when it is
  back. Not one line per failed round.
- Stopping the hub cancels the round in progress and closes the connection within a few seconds.

### 5.7 The meter board

The application layer keeps, for every enabled device, its current state in memory:

| Field | |
|---|---|
| device | key, name, type, unit id, line |
| driver facts | manufacturer, model, offered quantities |
| identity | serial number, model code, firmware; or none yet |
| latest reading | or none yet |
| available | yes / no |
| last answered | moment, or never |
| last problem | short text ("no answer", "connection refused", "exception 2 on block B"), or none |

and per line: connected or not, the duration of the last round, the last connection problem.

- The poll loop is the only writer. Reads are safe from any thread and return immutable snapshots.
- After every change the board tells its **observers** which device or line changed. Observers are
  the outputs; each is called in its own try/catch and must return quickly. An observer that needs
  time (MQTT) takes a note and does its work on its own thread.
- The board exists from start, filled from configuration, before the first round. An output can
  therefore show or announce every configured device immediately, as "not yet reached".

Nothing is persisted. After a restart the board is empty until the first round.

## 6. Stories

### Story 1: lines and devices in configuration

**Goal.** The installation is described in options, and a wrong description stops the hub with a
useful message.

**What changes.**

- `PowerHubOptions`, `LineOptions`, `DeviceOptions` (application layer; no library types).
- A validator (`IValidateOptions<PowerHubOptions>`) implementing every rule of 5.1, registered
  with validation at start. It needs the list of supported type names, which it takes from the
  registered drivers (an empty list until story 3; the test supplies one).
- `appsettings.json`: `"PowerHubOptions": { "Lines": [] }`.
- `README.md`: the configuration section with both tables, the example, and the note on
  environment variables and indexes. `compose.example.yaml`: a mounted configuration file.

**Acceptance.**

- The example of 5.1 is accepted.
- Each rule of 5.1, broken on its own, stops the hub with a message naming the entry and the
  rule. Two mistakes are both reported.
- No lines: the hub starts and logs one warning.

**Tests.** One per rule, on the validator, checking the message text names position and name.
Binding from a JSON document and from environment-style keys. Defaults. The "builds from the
committed configuration" test of epic 1 still passes.

### Story 2: quantities and readings

**Goal.** The vocabulary of 5.2 as domain types.

**What changes** (`PowerHub.Domain`): the quantity list with each quantity's unit; the reading;
the meter identity; a key type that enforces the format of 5.1. No dependency on anything.

**Acceptance.**

- A reading distinguishes "offered and unknown" from "not offered".
- A reading cannot be changed after it is built.
- An invalid key cannot be constructed.

**Tests.** Construction, the unknown / absent distinction, key validation (empty, upper case,
spaces, 33 characters, each accepted character class).

### Story 3: the driver abstraction and the SDM120M

**Goal.** Bytes from a meter become a reading, for the first meter type.

**What changes.**

- The driver interface of 5.3 (application layer) and a registry that finds a driver by type
  name without regard to case.
- `PowerHub.Infrastructure`: the SDM120M driver (5.4) and the big-endian float decode.
- Registration of the driver; the validator of story 1 now knows the type.
- `README.md`: the supported-meters table gets its first row, with a table of what is read.
- The skill's reference file: confirm it matches, correct whichever is wrong.

**Acceptance.**

- The bytes `43 66 33 34` at the voltage address decode to 230.2 V (the vendor's own example).
- All 21 quantities are decoded from their own address and no other.
- A reactive energy of 1.25 kvarh on the meter is 1250 varh in the reading.
- Every block's start and count are even; no block exceeds 80 registers.
- A missing block gives unknown for its quantities and values for the rest.
- A non-finite float gives unknown.

**Tests.**

- The vendor example, byte for byte.
- A table-driven test: fill four blocks with a distinct value per documented address, decode,
  and check each quantity gets the value from its address. This is the test that catches an
  off-by-one in the map.
- Missing block; NaN; infinity.
- Identification: serial, code and version from raw registers; the expected-code check.
- A completeness test over all registered drivers: every offered quantity is produced by decode,
  and decode produces nothing that is not offered.

### Story 4: the Modbus line client

**Goal.** Blocks can be read from a unit id on a line, and a dead connection heals.

**What changes.**

- The line client interface (application layer): read a block (table, start, count) from a unit
  id; returns the bytes in wire order or a typed failure (timeout, exception with its code,
  connection failure).
- `PowerHub.Infrastructure`: the FluentModbus implementation, with the rules of 5.6: lazy connect,
  a new connection after anything but a clean answer, `ResponseTimeout`.

**Acceptance.**

- Against a Modbus TCP server, input and holding blocks are read from two unit ids.
- After the server is stopped and started again the line works without a restart of the hub.
- Failures are distinguished: no answer, exception response, connection failure.

**Tests.** With the real library against a fake Modbus TCP server on the loopback interface
(`FakeModbusServer`; it stands in for a gateway, so this is not hardware): what goes on the wire,
each kind of failure, a new connection after a timeout, a server that closes, restarts or is not
there, cancellation. Through a small seam around connecting (`IModbusConnector`): the names of
socket errors, and that an unexpected exception is thrown and replaces the connection. The fake
line client and everything about rounds come with story 5.

### Story 5: polling and the meter board

**Goal.** Every enabled device is read every round, and the rest of the hub can see the result.

**What changes.**

- The meter board of 5.7 and the observer interface.
- The line poller implementing 5.5 (rounds, order, one failure not ending the round, timing) and
  the reconnect back-off of 5.6. Time comes from an injected `TimeProvider`.
- A hosted service that starts one poller per enabled line and stops them all on shutdown.
- `README.md`: how polling works in a paragraph, and how to choose `PollInterval` (devices on the
  line, baud rate), pointing at the numbers.
- `CLAUDE.md`: the data flow from line to board to observers.

**Acceptance.**

- Two devices on one line are read alternately, never at the same time.
- Two lines are read concurrently; with one line unreachable the other keeps its interval.
- A device whose first block times out costs one timeout in that round, not four.
- A device answering block B with an exception still delivers blocks A, C and D and stays
  available.
- An observer that throws does not stop the poll or the other observers.
- After a round that overruns `PollInterval` the next round starts at once. Rounds that keep
  overrunning log one warning; a single one logs nothing.
- Shutdown ends within a few seconds while a request is waiting for its timeout.

In this story every block is read every round; story 7 adds the slow blocks.

**Tests** (fake line client, fake clock, recording observer and logger): each acceptance point;
the order of requests on a line; no request overlaps another on the same line; round timing with
a round shorter and longer than the interval; back-off steps and their cap; log messages on
transitions only.

### Story 6: availability and identification

**Goal.** The hub knows which meters are there and which are not, and a missing meter does not
slow the others.

**What changes.**

- Availability on the board: unavailable after three consecutive rounds without an answer,
  available again on the first answer, with `OfflineRetryInterval` in between (5.5).
- Identification: read before a device's first reading and again when it becomes available after
  being unavailable; the model-code warning (5.4).
- `README.md`: what "unavailable" means and a short troubleshooting list (wrong unit id, gateway
  mode, serial settings), kept general.

**Acceptance.**

- A device that stops answering is unavailable after the third round, and is then tried once per
  `OfflineRetryInterval`.
- With one of two devices switched off, the other's readings arrive at `PollInterval`, apart from
  one timeout every `OfflineRetryInterval`.
- A device that answers again is available in that same round and its identity is read again.
- A device whose identification cannot be read still delivers readings.
- A wrong model code logs one warning, once.
- While a line's connection is down its devices become unavailable without any timeout being
  waited for.

**Tests.** Each acceptance point with the fake client and clock; the exact round in which the
state changes; that the retry interval is respected; that warnings are logged once.

### Story 7: fast and slow blocks

**Goal.** A one-second interval that a serial line can keep.

> **Changed after it was built** (decision 7i): the split is no longer the default. Without a
> `SlowPollInterval` every block is read every round; the story's behaviour applies to a line
> that sets one. The acceptance points below read "with `SlowPollInterval` set".

**What changes.**

- The poller reads fast blocks every round and slow blocks per `SlowPollInterval`, staggered over
  the line's devices, as in 5.5. Readings carry the slow values forward.
- `SlowPollInterval` in the options and the validator (longer than zero).
- The SDM120M driver marks block A fast and blocks B, C and D slow (5.4).
- `README.md`: which values update every second and which every ten, why, and the table of how
  many meters fit on a line at each baud rate. The skill's reference file: the same split.

**Acceptance.**

- With one device, block A is requested every round and blocks B, C and D once per
  `SlowPollInterval`.
- A device's first round, and its first round after being unavailable, reads all four blocks.
- With five devices on a line no round contains the slow blocks of more than one device, and
  every device's slow blocks are read once per `SlowPollInterval`. With more devices than rounds
  in a `SlowPollInterval`, each device's slow blocks are read as often as one-per-round allows.
- Between two slow reads every reading contains the slow quantities with their last values.
- A slow block that fails makes its quantities unknown in the readings that follow, until it is
  read successfully.
- With `SlowPollInterval` equal to `PollInterval`, or shorter, every block is read every round.

**Tests.** The sequence of requests over many rounds with the fake client and clock, for one,
five and twenty devices. Carry-forward. Failure of a slow block. The first-round and
back-from-unavailable cases. The validator rule.

## 7. Decisions

**7a. Devices are polled in sequence, lines in parallel.** A line is one RS485 bus: two requests
at once collide. Lines share nothing, so there is no reason for one to wait for another.

**7b. The driver is pure.** It turns bytes into values and nothing else. That makes the part most
likely to be wrong (a register map) the part that is easiest to test, straight from the vendor's
document.

**7c. Block reads, across undocumented addresses.** The vendor's document shows single-value
requests only. Reading 21 values one by one puts nearly twice as many bytes on the wire as four
blocks, and waits for the meter 21 times instead of 4. Field practice with this meter family is
to read blocks. Should a meter refuse a block,
the answer is an exception, which the hub reports per block (5.5) instead of failing silently;
the remedy is to split that block in the driver.

**7d. Unknown is not zero.** A power of 0 W and an energy total of 0 kWh are values people act on
and that statistics treat as real. Every layer carries "unknown" through to the output.

**7e. Validation stops the hub.** The alternative, skipping a bad entry and running with the
rest, hides the mistake: the missing meter looks like a meter that is switched off.

**7f. The key is chosen by the user and required.** It becomes part of every topic and id. A
generated key (position, unit id) would change when the configuration is reordered or a meter is
moved to another address, and take the device's history with it.

**7g. No setting is read to interpret the "total" energy.** The meter's measurement mode decides
what its total register means. Reading that setting and renaming or relabelling the value by it
would make the same key mean different things on different meters. The hub reports import, export
and total as three plain values and documents the difference.

**7h. A timeout is one second by default.** At the meter's factory baud rate the largest block
takes about a third of a second on the wire, plus the meter's and the gateway's own delays. One
second leaves room for a slow gateway and bounds what an absent meter costs to one round.

**7i. One second by default, for every value; fast and slow blocks on request.** Power is what
people watch and what automations react to, and a second is the resolution they expect. The
first version of this decision read only the fast block every round and the rest every ten
seconds, because that is what makes a one-second round reachable on a slow serial line (5.5).
It was reversed: a value that is ten seconds old on a page that updates every second looks
broken, and a default should not make the hub's output depend on which block a value happens to
be in. So every value is read every round, and the price is stated where a user chooses the
interval: at 2400 baud one SDM120M fills a one-second round, at 9600 baud about four do. The
split stays as an option (`SlowPollInterval`) for a line that cannot be made faster.

## 8. Risks

| Risk | Consequence | Mitigation |
|---|---|---|
| A meter or firmware version rejects a block that spans undocumented addresses | those quantities are unknown | reported per block in the log and on the dashboard; split the block in the driver (7c) |
| A meter needs a pause between two requests | sporadic timeouts on the second block | not seen in the documents; if it shows up, a per-line request delay is a small, non-breaking option |
| The gateway is in transparent mode | every request times out although the connection opens | the README's troubleshooting list and the skill's gateway reference name this first |
| A gateway that caches values answers for a meter that is off | the meter looks available and its values freeze | documented in the README; the hub cannot detect it |
| More devices on a line than the interval allows (at 2400 baud: more than one) | values update slower than configured | the overrun warning of 5.5 and the round duration on the dashboard; the README's table of meters per line and the advice to raise the baud rate; `SlowPollInterval` |
| Two masters on one line | slower rounds, in transparent mode corrupted frames | documented; one hub per line |
| The model code differs between hardware revisions of the same meter | a warning on a meter that works | it is only a warning, once; the text says the device is still read |
