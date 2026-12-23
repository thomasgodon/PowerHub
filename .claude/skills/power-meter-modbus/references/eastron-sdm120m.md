# Eastron SDM120 Modbus (SDM120M)

Single-phase DIN-rail energy meter with an RS485 Modbus RTU port.

**Source of truth:** *Eastron SDM120Modbus Smart Meter Modbus Protocol Implementation V2.4*
(Zhejiang Eastron Electronic Co., Ltd.). Everything under "From the protocol document" is taken
from it. Everything under "Not in the protocol document" is not, and says where it comes from.

The SDM120 range has several variants (pulse-only, CT-connected, different displays). This file is
about the direct-connected Modbus model. Before trusting the map on another variant, read the
**meter code** (holding register 464515): this document's meter reports `0x0020`.

## Contents

- From the protocol document
  - Serial line and addressing
  - Data format
  - Input registers (measurements)
  - Holding registers (settings and identification)
  - Worked examples
  - Oddities in the document
- Not in the protocol document
  - Reading several values in one request
  - Request size
  - Timing and poll interval
  - Sign of power
- What PowerHub reads

---

## From the protocol document

### Serial line and addressing

| Setting | Values | Default |
|---|---|---|
| Meter address (unit id) | 1 to 247 | 1 |
| Baud rate | 1200, 2400, 4800, 9600 | 2400 |
| Parity / stop bits | none / 1, even / 1, odd / 1, none / 2 | none / 1 |

- The broadcast address 0 is **not** supported.
- Valid function codes: **03** (read holding), **04** (read input), **08** (diagnostics),
  **16** (write holding).
- A change of parity / stop bits needs a restart of the meter to take effect.

Every meter leaves the factory at address 1. Several meters on one line each need their own
address, set on the meter before they share the bus.

### Data format

- Measurements are **32-bit IEEE 754 floats**. Each one occupies **two adjacent 16-bit registers**.
- **Big-endian, high word first:** the first register holds the most significant half, and within
  a register the high byte comes first. The four data bytes of a response are the float's bytes in
  order.
- **Requests must be in whole pairs.** The start address and the number of registers must both be
  even. A request that starts or ends in the middle of a float gets an error response.
- An error in a request (other than a parity or checksum error, which gets no answer at all)
  produces an **exception response**: the function code with its top bit set (`0x84` for a
  function 04 request) followed by a one-byte error code. The document refers to a table of
  exception codes but does not contain one; the codes are the standard Modbus ones.

### Input registers (measurements)

Function code **04**. "Register" is the number printed in the document; "Address" is what goes in
the request (register − 30001). Each row is 2 registers / 4 bytes, format float.

| Register | Address (dec) | Address (hex) | Parameter | Unit |
|---|---|---|---|---|
| 30001 | 0 | `0x0000` | Voltage | V |
| 30007 | 6 | `0x0006` | Current | A |
| 30013 | 12 | `0x000C` | Active power | W |
| 30019 | 18 | `0x0012` | Apparent power | VA |
| 30025 | 24 | `0x0018` | Reactive power | var |
| 30031 | 30 | `0x001E` | Power factor | none |
| 30071 | 70 | `0x0046` | Frequency | Hz |
| 30073 | 72 | `0x0048` | Import active energy | kWh |
| 30075 | 74 | `0x004A` | Export active energy | kWh |
| 30077 | 76 | `0x004C` | Import reactive energy | kvarh |
| 30079 | 78 | `0x004E` | Export reactive energy | kvarh |
| 30085 | 84 | `0x0054` | Total system power demand | W |
| 30087 | 86 | `0x0056` | Maximum total system power demand | W |
| 30089 | 88 | `0x0058` | Import system power demand | W |
| 30091 | 90 | `0x005A` | Maximum import system power demand | W |
| 30093 | 92 | `0x005C` | Export system power demand | W |
| 30095 | 94 | `0x005E` | Maximum export system power demand | W |
| 30259 | 258 | `0x0102` | Current demand | A |
| 30265 | 264 | `0x0108` | Maximum current demand | A |
| 30343 | 342 | `0x0156` | Total active energy | kWh |
| 30345 | 344 | `0x0158` | Total reactive energy | kvarh |

That is the whole table: 21 values. Addresses between the rows are not documented. In particular
this version of the document lists **no phase angle** and no per-phase values (the meter has one
phase). Do not add registers from a three-phase Eastron map.

**"Total" energy depends on the measurement mode** (holding register 463777, below):

| Mode | Total active energy is | |
|---|---|---|
| 1 | import | |
| 2 | import + export | default |
| 3 | import − export | |

So "total active energy" is not a fixed quantity: on a default meter behind a solar inverter it
counts both directions together. For a consumption or production figure use **import** (30073) and
**export** (30075), which mean the same in every mode.

### Holding registers (settings and identification)

Function code **03** to read, **16** to write. Address = register − 40001.

| Register | Address (hex) | Parameter | Format | Values |
|---|---|---|---|---|
| 40013 | `0x000C` | Relay pulse width | float, 2 regs | 60, 100 or 200 ms; default 100 |
| 40019 | `0x0012` | Network parity / stop | float, 2 regs | 0 = none / 1 stop (default), 1 = even / 1, 2 = odd / 1, 3 = none / 2; restart needed |
| 40021 | `0x0014` | Meter ID (Modbus address) | float, 2 regs | 1 to 247; default 1 |
| 40029 | `0x001C` | Baud rate | float, 2 regs | 0 = 2400 (default), 1 = 4800, 2 = 9600, 5 = 1200 |
| 40087 | `0x0056` | Pulse 1 output mode | float, 2 regs | 1 = import active, 2 = import + export active, 4 = export active, 5 = import reactive, 6 = import + export reactive, 8 = export reactive |
| 463745 | `0xF900` | Time of scroll display | hex, 1 reg | 0 to 30 s; default 0 = no scrolling |
| 463761 | `0xF910` | Pulse 1 output | hex, 1 reg | 0 = 0.001 kWh/imp (default), 1 = 0.01, 2 = 0.1, 3 = 1 kWh/imp |
| 463777 | `0xF920` | Measurement mode | hex, 1 reg | 1 = total is import, 2 = total is import + export (default), 3 = total is import − export |
| 464513 | `0xFC00` | Serial number | unsigned 32-bit, 2 regs | read only |
| 464515 | `0xFC02` | Meter code | hex, 1 reg | read only; `0x0020` |
| 464516 | `0xFC03` | Software version | hex, 1 reg | read only |

Notes:

- Settings in the first block are **floats** even where the value is a small integer: meter
  address 60 is written as the float 60.0 (`42 70 00 00`), not as the integer 60.
- The `0xF9xx` and `0xFCxx` registers are **single 16-bit registers** (the serial number is two),
  so the "whole pairs" rule of the float registers does not describe them. Read each on its own.
- "In general only one floating point value can be written per query."
- The three identification registers are what a driver can use to tell which meter it is talking
  to: serial number, meter code, software version.

### Worked examples

Read the voltage (input register 30001) from the meter at address 1. The bytes are Modbus RTU as
the document prints them; over Modbus TCP the address and checksum are replaced by the MBAP header
and the unit id, the rest is the same.

Request:

```
01 04 00 00 00 02 71 CB
│  │  └─┬─┘ └─┬─┘ └─┬─┘
│  │    │     │     └ CRC (low byte first)
│  │    │     └ number of registers: 2
│  │    └ start address: 0x0000
│  └ function 04, read input registers
└ meter address 1
```

Response, a voltage of 230.2 V:

```
01 04 04 43 66 33 34 1B 38
         └────┬────┘
              └ float 0x43663334 = 230.2
```

Use this pair as the decode test for a driver: the bytes `43 66 33 34`, in that order, must give
230.2.

Write the meter address 60 (holding register 40021, address `0x0014`), function 16:

```
request   01 10 00 14 00 02 04 42 70 00 00 67 D5      (0x42700000 = 60.0)
response  01 10 00 14 00 02 E0 08
```

### Oddities in the document

Quote the document, but know where it disagrees with itself:

- The holding-register read example asks for "Network Node" at address `0x0000` with a count of
  `0x14` registers, then shows a 4-byte response described as "Demand Time as 1". Neither
  parameter is in this meter's table; the example was carried over from another model. Do not
  derive a register from it.
- The write example calls register `0x0014` "Network Node"; the table calls it "Meter ID". Same
  register.
- For "Pulse 1 output mode" the word "(default)" is printed after value 4 (export active energy).
  It may belong to another line. Treat the default as unconfirmed and read the register.
- The demand rows of the input table (30085 to 30265) have their unit and format columns swapped.
  The values are floats in the units shown above.

---

## Not in the protocol document

Nothing in this section is stated by Eastron's document. Each point says what it rests on. Confirm
on a real meter before relying on it.

### Reading several values in one request

The document only shows a request for one value (two registers). Whether a request may span
several values **and the undocumented addresses between them** is not stated.

Open-source integrations for this meter family commonly read one long block starting at address 0,
undocumented addresses included, rather than one value per request, and are in wide use with
SDM120 Modbus meters. That is field practice, not a vendor statement. PowerHub's driver reads
blocks on that basis. If a meter (or a firmware version) answers a block with an exception, the
fix is to split the block at the gap, not to drop the value.

A natural grouping, all starts and counts even:

| Block | Start (hex) | Registers | Covers |
|---|---|---|---|
| A | `0x0000` | 32 | voltage … power factor |
| B | `0x0046` | 26 | frequency … maximum export power demand |
| C | `0x0102` | 8 | current demand, maximum current demand |
| D | `0x0156` | 4 | total active energy, total reactive energy |

Blocks A and B contain undocumented addresses; C contains the gap between its two values.

### Request size

The document gives no maximum number of registers per request. Other Eastron protocol documents
limit a request to 40 parameters (80 registers). Staying at or below that is the safe assumption;
the grouping above does. The Modbus limit of 125 registers per read applies in any case.

### Timing and poll interval

The document gives no response time. What can be calculated is the time on the wire: one character
is 10 bits with the default 8 data bits, no parity, 1 stop bit, so 2400 baud moves 240 bytes per
second. A read of *n* registers is an 8-byte request and a 5 + 2*n*-byte response.

| Block | Bytes on the wire | at 2400 baud | at 9600 baud |
|---|---|---|---|
| A (32 regs) | 8 + 69 | 0.32 s | 0.08 s |
| B (26 regs) | 8 + 57 | 0.27 s | 0.07 s |
| C (8 regs) | 8 + 21 | 0.12 s | 0.03 s |
| D (4 regs) | 8 + 13 | 0.09 s | 0.02 s |
| all four | | **0.80 s** | **0.20 s** |

Add the meter's own response delay and the silent gaps between frames to each request. So at the
factory baud rate reading everything takes one meter roughly a second, and meters on one line are
read one after another.

PowerHub polls once per second by default and reads **all four blocks every round**, so that
every value is as fresh as the poll interval. With `SlowPollInterval` set on the line (opt-in, for
a line that is too slow for its meters) it reads **block A every round** and blocks B, C and D
only once per `SlowPollInterval`, for one meter per round. What fits on a line:

| Baud rate | All four blocks | Meters per one-second round, roughly | Block A alone | The same with `SlowPollInterval` set |
|---|---|---|---|---|
| 2400 | 0.80 s | 1 | 0.32 s | 2 |
| 4800 | 0.40 s | 2 | 0.16 s | 4 |
| 9600 | 0.20 s | 4 | 0.08 s | 8 |

"Roughly" because the meter's and the gateway's delays per request are not documented and come on
top (four requests per meter instead of one, so they weigh more when everything is read);
measure the round duration (the dashboard shows it) rather than trusting the table. For more
meters than fit, raise the baud rate (on every meter on the line and on the gateway's serial
side), set `SlowPollInterval`, split the meters over two lines, or choose a longer poll interval.

### Sign of power

The document does not say what sign active power has while exporting. Meters of this kind
generally report import as positive and export as negative, and the direction depends on how the
meter is wired (line and load terminals). PowerHub publishes the value as the meter reports it and
does not flip it.

---

## What PowerHub reads

All 21 input registers, every round (with `SlowPollInterval` set on the line: block A every
round, blocks B, C and D at the slow interval). Plus the
three identification registers (serial number, meter code, software version) when a meter is
first reached and when it comes back after being unavailable. It writes nothing.

Units: the hub keeps every value in the meter's unit except the three reactive energies, which
the meter reports in kvarh and the hub publishes in varh (× 1000).

Identification as the hub shows it: the serial number as a decimal number (unsigned 32-bit, high
word first); the meter code and the software version as four hex digits (`0020`), because the
document gives their format only as "Hex" and does not say how a version number is laid out in
the register.

The driver is `PowerHub.Infrastructure/Meters/Eastron/Sdm120mDriver.cs`; its map is pinned a
second time in `PowerHub.Tests/Meters/Sdm120mDriverTests.cs`.

Keep this file and the driver in step: a register added to one is added to the other in the same
change.
