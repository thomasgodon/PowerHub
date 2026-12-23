# Epic 3: MQTT output with Home Assistant discovery

| | |
|---|---|
| Date | 2026-12-23 |
| Status | built |
| Needs | epic 2 |

## 1. Why

A reading inside the hub is of no use to anybody. MQTT is the transport almost every home
automation system and a good many other tools can read, and Home Assistant's MQTT discovery turns
"a JSON document on a topic" into "a device with typed entities" without the user writing any
configuration on the receiving side.

The aim is that a user gives the hub a broker address and then finds every configured meter in
Home Assistant as a device, with correct names, units and classes, usable in the energy dashboard
as it is.

## 2. Outcome and definition of done

- With a broker host configured, every enabled device appears in Home Assistant as its own
  device, without any configuration there.
- Import and export energy can be selected in Home Assistant's energy dashboard as they are.
- A meter that stops answering shows as unavailable, not as zero.
- A broker that is down, slow or unreachable never delays a poll.
- Without a broker host the hub runs normally and says once that MQTT is not configured.
- The README documents the public interface: options, topics, every JSON key.
- `dotnet build` and `dotnet test` pass. No test needs a broker.

## 3. Scope

In scope: the MQTT connection, one state document and one availability topic per device, Home
Assistant device discovery, TLS, the documentation of all of it.

Out of scope:

- Commands. The hub is read-only; it subscribes to nothing but Home Assistant's birth message.
- Setting up a broker. The README gives examples.
- Removing from Home Assistant a device that was taken out of the configuration (section 5.7).
- Other discovery schemes than Home Assistant's.

## 4. Contract

This section is the hub's public MQTT interface. `P` is the topic prefix (default `powerhub`),
`K` a device's key from the configuration.

### 4.1 Options

Section `MqttOptions`.

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | switch for the whole output |
| `Host` | none | the broker. Without it MQTT is inactive: one warning at start, nothing else |
| `Port` | `1883`, or `8883` with `UseTls` | |
| `Username`, `Password` | none | the password is never logged |
| `UseTls` | `false` | encrypt the connection; the broker's certificate is always checked |
| `CaCertificatePath` | none | a private CA to trust, for a broker with a self-signed certificate |
| `AllowUntrustedCertificates` | `false` | last resort: encrypts, but no longer proves who the broker is |
| `ClientId` | the topic prefix | must be unique on the broker |
| `TopicPrefix` | `powerhub` | |
| `DiscoveryEnabled` | `true` | publish Home Assistant discovery |
| `DiscoveryPrefix` | `homeassistant` | |
| `MinPublishInterval` | `00:00:01` | a device's state is never published more often than this |
| `HeartbeatInterval` | `00:01:00` | a device's state is published at least this often, also unchanged |

Two hubs on one broker need two topic prefixes (and so two client ids). Anything that is not a
real installation, such as a development instance, uses its own prefix: with the default prefix
it would write made-up values into real entities.

### 4.2 Topics

| Topic | Payload | QoS | Retained |
|---|---|---|---|
| `P/status` | `online` / `offline`; `offline` is also the last will | 1 | yes |
| `P/K/availability` | `online` while the device answers, otherwise `offline` | 1 | yes |
| `P/K/state` | one flat JSON object with every value of the device | 0 | yes |
| `<DiscoveryPrefix>/device/<device id>/config` | discovery | 1 | no |

The device id is `P_K`, for example `powerhub_meter1`.

### 4.3 State

```json
{
  "voltage": 230.2,
  "current": 1.87,
  "active_power": 412,
  "power_factor": 0.957,
  "frequency": 50.01,
  "import_active_energy": 1284.337,
  "export_active_energy": 0.0,
  "…": "…"
}
```

- Keys are the quantity names in `snake_case`, the same for every meter type.
- A device's document holds exactly the quantities its meter type offers. A quantity the type
  does not offer is absent.
- A quantity the type offers but the hub does not currently know is `null`. Never `0`.
- Numbers are JSON numbers in the unit the entity declares, rounded:

| Unit | Decimals |
|---|---|
| W, VA, var | 0 |
| V | 1 |
| A | 2 |
| Hz | 2 |
| power factor | 3 |
| kWh | 3 |
| varh | 0 |

- Key order is fixed, so that two documents with the same values are the same text.

### 4.4 Entities

One row per quantity. The table is this version's complete list (the Eastron SDM120M's).

| Key | Name | Unit | Device class | State class | Enabled by default |
|---|---|---|---|---|---|
| `voltage` | Voltage | V | `voltage` | `measurement` | yes |
| `current` | Current | A | `current` | `measurement` | yes |
| `active_power` | Power | W | `power` | `measurement` | yes |
| `apparent_power` | Apparent power | VA | `apparent_power` | `measurement` | no |
| `reactive_power` | Reactive power | var | `reactive_power` | `measurement` | no |
| `power_factor` | Power factor | none | `power_factor` | `measurement` | yes |
| `frequency` | Frequency | Hz | `frequency` | `measurement` | yes |
| `import_active_energy` | Energy import | kWh | `energy` | `total_increasing` | yes |
| `export_active_energy` | Energy export | kWh | `energy` | `total_increasing` | yes |
| `import_reactive_energy` | Reactive energy import | varh | `reactive_energy` | `total_increasing` | no |
| `export_reactive_energy` | Reactive energy export | varh | `reactive_energy` | `total_increasing` | no |
| `total_active_energy` | Energy total | kWh | `energy` | `total` | no |
| `total_reactive_energy` | Reactive energy total | varh | `reactive_energy` | `total` | no |
| `total_power_demand` | Power demand | W | `power` | `measurement` | no |
| `max_total_power_demand` | Maximum power demand | W | `power` | `measurement` | no |
| `import_power_demand` | Import power demand | W | `power` | `measurement` | no |
| `max_import_power_demand` | Maximum import power demand | W | `power` | `measurement` | no |
| `export_power_demand` | Export power demand | W | `power` | `measurement` | no |
| `max_export_power_demand` | Maximum export power demand | W | `power` | `measurement` | no |
| `current_demand` | Current demand | A | `current` | `measurement` | no |
| `max_current_demand` | Maximum current demand | A | `current` | `measurement` | no |

- The seven enabled values are what a user looks at or adds up. Everything else is offered and
  disabled: one click in Home Assistant, instead of fourteen entities nobody asked for on every
  meter.
- The two "total" energies have state class `total`, not `total_increasing`: depending on a
  setting of the meter the total is import + export or import − export, and the second can go
  down. Declared as always-increasing, every decrease would be counted as a reset.
- Reactive energy is published in `varh`, the base unit, whatever unit the meter reports it in
  (the SDM120M reports kvarh; its driver converts).
- Verified in story 4 against Home Assistant's documentation (decision 7h): every unit and
  device class of this table is accepted, `power_factor` without a unit included. The
  `reactive_energy` class sets the minimum Home Assistant version: 2025.6.

### 4.5 Availability

A device is `online` on `P/K/availability` when it delivered a reading within the last
`max(10 s, 3 × its line's PollInterval)`, and `offline` otherwise, including from start until its
first reading.

The MQTT side measures this itself from the arrival times of readings. It does not depend on
being told that a device went away.

### 4.6 Publishing

Per device:

- publish the state when its JSON text differs from the last one sent;
- at most once per `MinPublishInterval`;
- at least once per `HeartbeatInterval`;
- never while the device is offline. The retained state keeps the last values; the availability
  topic says they are stale.

### 4.7 Discovery

Home Assistant device-based discovery: one message per device, not retained.

```json
{
  "dev": { "ids": ["powerhub_meter1"], "name": "Meter 1",
           "mf": "Eastron", "mdl": "SDM120M", "sn": "<serial>", "sw": "<meter firmware>" },
  "o":   { "name": "PowerHub", "sw": "1.0.0", "url": "https://github.com/thomasgodon/PowerHub" },
  "availability": [ { "topic": "powerhub/status" }, { "topic": "powerhub/meter1/availability" } ],
  "availability_mode": "all",
  "state_topic": "powerhub/meter1/state",
  "cmps": {
    "active_power": {
      "p": "sensor",
      "unique_id": "powerhub_meter1_active_power",
      "name": "Power",
      "unit_of_measurement": "W",
      "device_class": "power",
      "state_class": "measurement",
      "value_template": "{{ value_json.active_power }}"
    }
  }
}
```

When a device's discovery message is sent:

- after connecting, for every enabled device, **without waiting for its first reading**;
- again when its device information changes (the serial number and firmware become known with
  the first identification, and change when a meter is replaced);
- again for all devices when `<DiscoveryPrefix>/status` says `online` (Home Assistant's birth
  message), each after its own random delay of 1 to 5 seconds;
- after every reconnect.

After a device's discovery message the hub republishes `P/status`, that device's availability
and, if it is online, its state.

Rules:

- Component key = state JSON key. `unique_id` = `<device id>_<key>` and never changes.
- The device's name is the `Name` from the configuration. Manufacturer and model come from the
  meter type. Serial number and firmware are left out until they are known.
- **Ids hold no serial number.** Replacing a meter keeps the device, its entities and their
  history; only the serial number in the device information changes.
- **The hub never sets entity ids.** Home Assistant derives them and the user may rename them.
- Entity names are short, in sentence case, without the device name.
- A device announces exactly the quantities its meter type offers.
- Disabled-by-default entities carry `"enabled_by_default": false`. Home Assistant applies that
  flag only the first time it sees an entity, so changing the list later affects new
  installations only.
- The README states the minimum Home Assistant version: **2025.6** (device-based discovery
  needs 2024.11; the `reactive_energy` device class needs 2025.6; see decision 7h).

### 4.8 Behaviour

- **MQTT never blocks a poll.** The board's observer call only records which device changed and
  when, and returns. Connecting and publishing run in a background service.
- Connect with a clean session and the last will. Reconnect with back-off from 1 to 30 seconds.
  After a reconnect: status, discovery, availability, state, in that order per device.
- On shutdown: publish `offline` on `P/status`, disconnect, bounded by a few seconds, never
  throwing.
- With `Enabled` and no `Host`: one warning naming `MqttOptions__Host` and
  `MqttOptions__Enabled=false`, then nothing. With an unreadable `CaCertificatePath`: one error,
  then nothing. In both cases the rest of the hub runs.
- TLS is off by default, because a stock broker has no certificate. When a password would be
  sent unencrypted to a machine other than the hub's own (`localhost`, a loopback address,
  `host.docker.internal`), the hub logs one warning at start.
- The broker's certificate is checked against the system's trust store or the given CA, and its
  host name is checked in both cases. Only `AllowUntrustedCertificates` skips the check, with a
  warning.
- The password appears in no log message.

## 5. Design

### 5.1 Shape

```
meter board ──observer──► MqttOutput (note: device K changed at T) ──wake──► MqttPublisherService
                                                                                  │ owns the connection
                                                                                  ▼
                                                                             MqttSession (one per connection)
                                                                                  │ one DevicePublisher per device
                                                                                  ▼
                                                                             IMqttConnection ── MQTTnet
```

- Everything lives in `PowerHub.Infrastructure/Mqtt/`.
- `IMqttConnection` is the hub's own small interface (connect, publish, subscribe, receive).
  **One class references MQTTnet**; everything else is tested against a fake connection.
- A session has no timer or thread of its own: the service calls it (start, message received,
  tick, stop), one call at a time. That is what makes its behaviour testable with a fake clock.
- A new session per connection means that "what was already sent" starts empty after every
  reconnect, which is exactly what the contract asks for.
- Time comes from an injected `TimeProvider` everywhere.

### 5.2 One catalogue

A single table lists every quantity's key, name, unit, device class, state class, default
enablement and rounding. The state document and the discovery message are both built from it, so
a key cannot exist in one and not the other.

A test fails, naming the quantity, when a quantity exists in the domain without a catalogue row,
and when a driver offers a quantity that does not reach the state document.

### 5.3 Pure functions

Each of these takes values and returns a value, with no connection and no clock of its own:

| Function | Input → output |
|---|---|
| state document | device snapshot → JSON text |
| discovery message | device information, offered quantities, options → JSON text |
| availability | time of last reading, now, poll interval → online or offline |
| publish policy | last sent text and time, current text, now, options → publish or not |
| topics | options, key → every topic and the device id |

They carry the whole contract and are tested exhaustively; the session only calls them.

### 5.4 What triggers a discovery message

The discovery input of a device is: its name, manufacturer, model, serial number, firmware and
offered quantities. The session sends discovery when that input differs from the one it last sent
for the device, which covers "first time", "identity became known" and "meter replaced" with one
rule.

### 5.5 Status for the dashboard

The output reports three things to the rest of the hub: enabled, active (enabled and a host),
connected. Epic 4 shows them.

### 5.6 Many devices

Fifty devices are fifty state topics, fifty availability topics and fifty discovery messages on
one connection. Publishing is per device and in sequence on the service's loop. After a reconnect
the full set is sent once; a broker handles that without trouble. No batching is built.

### 5.7 Devices that leave the configuration

When a device is removed or disabled, or its key is changed, the hub no longer knows the old key.
What stays behind: two retained messages on the broker (`P/<old key>/state` and
`…/availability`) and the device in Home Assistant.

The hub does not clean these up: it would have to remember past configurations, and it keeps no
state on disk. The README explains the two manual steps (delete the device in Home Assistant;
clear the two retained topics) and says plainly that **changing a key creates a new device**.

## 6. Stories

### Story 1: options, topics and the connection

**Goal.** A connection to the broker that looks after itself and never touches a poll.

**What changes.**

- `MqttOptions` with the defaults of 4.1 and derived values (effective port, client id, active).
- `MqttTopics`; `IMqttConnection`; the MQTTnet implementation; the fake.
- The certificate check and the unencrypted-password check.
- `MqttPublisherService`: connect with last will and clean session, `online` on connect,
  back-off, `offline` and disconnect on shutdown, the two "configured but unusable" cases.
- `MqttOutput` registered as a board observer; reports the status of 5.5.
- `appsettings.json`: the `MqttOptions` section with defaults and an empty host.

**Acceptance.**

- With a broker: `P/status` is `online`, retained; killing the hub makes it `offline` through
  the last will; stopping it normally makes it `offline` at once.
- Broker stopped and started: the hub reconnects by itself, waiting 1, 2, 4 … 30 seconds.
- No host: one warning, no connection attempt, polling unaffected.
- A broker that accepts the connection and then stalls does not delay a poll.

**Tests.** Option defaults and derived values, binding from empty strings. Topics. Back-off
sequence. Certificate trust: system store, private CA, wrong host name, untrusted allowed. The
password warning for each kind of host. The service against the fake connection and clock:
connect, last will content, reconnect, shutdown, the two unusable cases log exactly once. A test
that no log message contains the password.

### Story 2: the catalogue and the state document

**Goal.** A device's values as the JSON of 4.3.

**What changes.** The catalogue (4.4, 5.2); the state builder with rounding and `null`.

**Acceptance.** The document of a device holds exactly its type's quantities, in fixed order,
rounded as in 4.3, with `null` for unknown and no key for "not offered".

**Tests.** A golden document for a full SDM120M reading. Rounding at the boundaries of each unit
(including a value that rounds to `-0`: it is written as `0`). Unknown → `null`. The two
completeness tests of 5.2. Same values → same text.

### Story 3: availability and publishing

**Goal.** State on the broker follows the meter, without flooding and without lying.

**What changes.** The availability and publish-policy functions; the session publishing state
and availability per device.

**Acceptance.**

- A device's availability is `offline` from start, `online` with its first reading, `offline`
  after the period of 4.5 without one.
- Unchanged values are published once per heartbeat; changing values at most once per minimum
  interval; nothing while offline.
- One device going offline changes nothing for another.

**Tests.** Both functions over their boundaries (exactly at the limit, just before, just after).
The session with two devices and a fake clock: each acceptance point, and that the messages have
the QoS and retain flags of 4.2.

### Story 4: Home Assistant discovery

**Goal.** Devices appear in Home Assistant by themselves and stay correct.

**What changes.** The discovery builder; the session's discovery triggers (4.7, 5.4) and the
subscription to Home Assistant's birth topic; `DiscoveryEnabled`.

Before building: settle the point marked "to verify" in 4.4 from Home Assistant's documentation,
and record the outcome in section 7.

**Acceptance.**

- A fresh Home Assistant with the MQTT integration shows one device per enabled meter, named as
  configured, with the entities of 4.4, seven of them enabled.
- Import and export energy are offered by the energy dashboard.
- Restarting Home Assistant brings the devices back without restarting the hub.
- A meter that has not answered yet is present and unavailable.
- After the first identification the device shows serial number and firmware.
- With `DiscoveryEnabled=false` nothing is published under the discovery prefix; state and
  availability are unchanged.

**Tests.** Golden discovery messages: with and without identity. The list of enabled-by-default
keys written out in a test, so that a change to it is deliberate. Unique ids. No entity id in any
message. Triggers with the fake connection and clock: after connect, on changed input, after the
birth message with the delay, after reconnect, and the republish that follows.

### Story 5: documentation

**Goal.** A user can set MQTT up and build on it from the README alone.

**What changes.**

- `README.md`, section "Home Assistant over MQTT": the options table, the topics, the complete
  key table (key, meaning, unit), what `null` and unavailable mean, the three energy values and
  which to use, the minimum Home Assistant version, what happens when a meter is replaced, a key
  is changed or a device is removed (5.7), two layouts (broker on the same machine; broker
  elsewhere with TLS).
- Example compose files for both layouts and an example broker access-control list
  (`docs/examples/`) that gives the hub write access to its prefix and to its discovery topics,
  read access to Home Assistant's birth topic, and nothing else.
- `CLAUDE.md`: the MQTT folder's structure and rules, and the maintenance rule: a new quantity
  needs a catalogue row and a README row in the same change.

**Acceptance.** Every key of the catalogue is in the README's table and the other way round.

**Tests.** A test that reads the README and compares its key table with the catalogue, so the
two cannot drift apart. (Built: the options table and the topics table are compared with the
code in the same way.)

## 7. Decisions

**7a. One Home Assistant device per meter.** A meter is the thing a user thinks of, names and
replaces. One device for the whole hub would put every meter's entities in one list and would
tie their availability together.

**7b. MQTT is on by default and inactive without a host.** It is the hub's main output: a user
should have to give a broker address and nothing else. A hub without that address must still
start, so "on" without a host is a warning, not a failure.

**7c. Discovery does not wait for the first reading.** A meter that is switched off when the hub
starts would otherwise not exist in Home Assistant until it is switched on, and the user could
not tell a missing meter from a missing configuration. Manufacturer and model are known from the
type; the serial number follows.

**7d. Availability scales with the poll interval.** A fixed ten seconds would mark every device
on a line polled once a minute as offline most of the time. Three intervals tolerate two missed
polls; ten seconds is the floor for fast lines.

**7e. Not retained discovery.** Retained discovery messages bring deleted devices back and
outlive the hub. Home Assistant's birth message is the documented way to re-announce.

**7f. Rounding.** Measurement noise in the last digit would make every document different and
defeat "publish on change". The decimals of 4.3 keep what the meter can resolve: hundredths of an
ampere matter for a small load on a single-phase meter, tenths of a volt do, fractions of a watt
do not.

**7g. No hub-side derived values.** No net power, no sums over meters, no daily counters. Those
are choices about an installation, and the receiving system is the place for them.

**7h. The minimum Home Assistant version is 2025.6.** Checked for story 4 against Home
Assistant's documentation (the MQTT integration, the sensor integration, the MQTT sensor) and
its release notes:

- `power_factor` is documented as "without a unit or in %": the entity is announced without a
  unit and its value is the plain factor (0.957).
- `var` (`reactive_power`), `VA` (`apparent_power`), `varh` (`reactive_energy`), `kWh`
  (`energy`), `Hz`, `V`, `A` and `W` are all listed for their class.
- Device-based discovery (the `device` topic with `cmps`) came with 2024.11; the origin (`o`) is
  required in it, and `availability` and `state_topic` at the top level apply to every
  component.
- The `reactive_energy` device class came with **2025.6**. An older Home Assistant rejects an
  entity with a device class it does not know, so 2025.6 is the minimum, not 2024.11. The three
  reactive energies are disabled by default, but they are still announced. Announcing them
  without a device class on older versions would need the hub to know the receiver's version,
  which it does not; leaving the class out for everybody would make the entities worse for
  current versions. Neither was done.
- Not checked against a running Home Assistant: no test needs one. The acceptance points of
  story 4 that name Home Assistant are covered by the documented format and the golden tests.

## 8. Risks

| Risk | Consequence | Mitigation |
|---|---|---|
| A unit or device class is not accepted by the minimum Home Assistant version | an entity is rejected at discovery | verified before story 4 was built (7h: the minimum became 2025.6); golden tests pin the result |
| Two hubs with the same prefix or client id | they disconnect each other in a loop, or overwrite each other's values | documented with the options; the default client id follows the prefix |
| The total energies are used in the energy dashboard | double counting on a meter that sees both directions | disabled by default; the README says which values to use |
| A user changes a key | a new device, the old one orphaned | stated with the option and in the README |
| A large installation reconnects | a burst of messages | per-device sequence; no action unless it proves a problem |
