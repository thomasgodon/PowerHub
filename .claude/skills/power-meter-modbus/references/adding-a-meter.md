# Adding a meter type

A meter type in PowerHub is a **driver**: the knowledge of which registers to read from one model
and what they mean. Everything else (lines, polling, MQTT, the dashboard) is shared and does not
know one meter from another.

This file describes the approach. The project's `CLAUDE.md` names the classes and folders as they
are today; follow it for where things go.

## 1. Get the vendor's protocol document

Not a forum post, not another integration's source code, not a similar model's map. Those are
useful for cross-checking and for the things a vendor document leaves out, but a register table
copied from a secondary source carries its mistakes along.

From the document, write down:

- the exact model and document version it covers, and any register that identifies the model;
- function code per table (input or holding);
- for each value: documented register number, zero-based address, data type, register count,
  unit, scaling factor if any;
- byte order and word order, with one worked example from the document to test against;
- serial defaults: address, baud rate, parity, stop bits;
- limits: registers per request, alignment rules, response timing;
- what "unavailable" looks like on this meter (a sentinel such as `0xFFFF` or NaN, an exception,
  or nothing);
- sign conventions for power, and what each energy counter counts (import, export, net, total,
  resettable).

Where the document is silent, say so in the reference file under a separate heading and name what
the statement rests on instead. Somebody debugging a meter needs to know which facts to doubt.

## 2. Write the reference file

Add `references/<vendor>-<model>.md` to this skill, with the structure of the existing ones
(source, serial line, data format, register tables, worked example, what the document leaves out,
what PowerHub reads), and add the meter to the two tables in `SKILL.md`. Keep it generic: no real
hosts, addresses, serial numbers or installations.

Do this before the code. The driver is then written from the reference file, and the next change
to the driver has something to be checked against.

## 3. Write the driver

- **Register blocks.** Group the values into a few block reads rather than one request per value:
  on a slow serial line the number of requests decides how long a poll takes. Respect the meter's
  alignment rules and request limit.
- **Decode.** Decode with the meter's byte and word order. Test it with the worked example from
  the vendor document, byte for byte.
- **Map to the common reading.** Every meter fills the same reading model, in the same units
  (W, VA, var, V, A, Hz, kWh, varh). Convert in the driver, so that nothing downstream needs to
  know that one meter reports Wh and another kWh.
- **Unknown stays unknown.** A value this meter does not offer is `null`, not `0`. A three-phase
  value on a single-phase meter is simply absent. A sentinel or a non-finite float decodes to
  `null`.
- **Identification.** Read serial number, model code and firmware version where the meter offers
  them; they go into the device information, never into topics or ids.
- **Read only.** A driver does not write settings.

## 4. Everything that must change with it

A value that is read but not shown anywhere is a bug waiting for somebody to notice. In the same
change:

- the type's name in the configuration (`Type`), and the list of valid types in the error message
  for an unknown one;
- a row in the MQTT entity catalogue for every new value, with unit, device class and state class
  (energy counters: `total_increasing`, or `total` for a net counter that can go down);
- the dashboard, if the value is of a kind it does not show yet;
- the README: the supported-meters table and the table of JSON keys;
- tests: decoding from raw register blocks (including the vendor's worked example), mapping to the
  common reading, and unavailable values staying `null`.

## 5. Things that go wrong

| Mistake | How it shows |
|---|---|
| Documented register number used as the wire address | every value is the neighbouring one, or an exception |
| Input registers read with the holding function code, or the reverse | exceptions, or plausible numbers that are really settings |
| Word order swapped | values of absurd magnitude, or tiny denormal numbers |
| A map from a sibling model | some values right, others zero or exceptions |
| A block read across a gap the meter does not accept | an exception for the whole block: split the block |
| Unknown decoded as zero | a power of 0 W or an energy total of 0 kWh in the history, and a counter "reset" in the statistics |
| A net or mode-dependent counter declared `total_increasing` | Home Assistant counts every decrease as a new cycle and the energy figures inflate |
