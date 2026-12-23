# RS485-to-Ethernet gateways

Most energy meters speak **Modbus RTU** on an RS485 line. PowerHub speaks **Modbus TCP**. In
between sits a gateway (also sold as a "serial server" or "serial device server"). PowerHub calls
one gateway with the meters behind it a **line**.

```
PowerHub ──TCP──► gateway ──RS485──► meter 1, meter 2, … (one after another)
```

What a gateway does differs per vendor and model. The concepts below are general. Vendor details
are examples and say which product they come from; check the manual of the gateway in use.

## The two modes

Almost every gateway offers both. **They are not compatible**, and the wrong one is the usual
reason a new line does not work.

| | Modbus TCP ↔ RTU conversion | Transparent (RTU over TCP) |
|---|---|---|
| What goes over TCP | Modbus TCP frames (MBAP header, no CRC) | the raw serial bytes: an RTU frame with its CRC |
| What the gateway does | rewrites each request into an RTU frame, adds the CRC, waits for the answer, rewrites it back | copies bytes in both directions without looking at them |
| Usual port | 502 | vendor-specific |
| Usually the factory default | no | **yes** |
| PowerHub | **supported** | not supported |

PowerHub needs **conversion mode**. The unit id in the Modbus TCP request becomes the meter
address on the RS485 line, which is how one gateway reaches several meters.

Each line in PowerHub's configuration has a `Protocol` setting. `ModbusTcp` is the only value
today; RTU over TCP would be a second value, added without changing existing configurations.

### Telling them apart

| Symptom | Likely cause |
|---|---|
| The TCP connection opens, every request times out | gateway in transparent mode: it forwards the Modbus TCP bytes to the bus unchanged, no meter recognises them and none answers |
| Connection refused | wrong port, or the gateway is set up as a TCP *client* instead of a server |
| Some unit ids answer, one does not | that meter: wrong address, not powered, or wired with A and B swapped |
| Nothing answers on any unit id, mode is right | serial settings of gateway and meters differ, or the RS485 wiring |
| Answers arrive but the values are garbage | registers or byte order in the driver, not the gateway |
| Values look right but lag or never change | a caching gateway mode (below) |

## Serial settings live in two places

The gateway's serial side must use exactly the meter's baud rate, parity and stop bits. A new
meter and a new gateway rarely agree out of the box: many meters ship at a low rate such as
2400 baud while gateways default to a higher one. All meters on one line share one set of serial
settings, and each needs its own Modbus address.

Changing the baud rate of a line means changing every meter on it and then the gateway. Until the
last one is changed the line is partly unreachable, so do it with physical access to the meters.

## Caching ("storage") modes

Some gateways can poll the meters by themselves and answer TCP requests from their own memory. A
vendor may call this a storage-type gateway; it is sometimes the default once conversion is
switched on. It makes the gateway answer quickly, but the hub then reads the gateway's copy, with
the gateway's timing: values lag, and a meter that has stopped answering can go on looking alive.

For a hub that polls on its own schedule and reports a meter as unavailable when it stops
answering, choose the plain pass-through (non-storage) variant where the gateway offers the
choice.

## More than one master

RS485 has room for one request at a time. A gateway in conversion mode serialises requests from
several TCP clients, so a second master (another tool, a second hub) works but takes its share of
the line: every client's polls get slower. In transparent mode two clients corrupt each other's
frames. Run one hub per line where possible, and stop other polling tools while measuring how
long a poll takes.

## Timeouts

A request to a meter that is not there costs a full timeout, during which the line does nothing
else. With several meters on a line one dead meter slows the others' updates by that much per
poll. Two timeouts are in play: the gateway's own wait for the serial answer and the hub's wait
for the TCP answer. The hub's should be the longer one, or it gives up on answers that are still
on their way.

A gateway that gives up on a meter either stays silent or answers with an exception of its own:
code **10** (gateway path unavailable) or **11** (gateway target device failed to respond). Those
two codes come from the gateway, not from the meter. They mean "the meter did not answer" and
must not be read as "the meter is there and refused the request" (codes 1 to 8).

A late answer is dangerous on a connection that is re-used: a Modbus TCP response carries the
transaction number and unit id of its request, and a client that does not compare them takes the
late answer for the answer to the *next* request, which may be for another meter.

What PowerHub does (`PowerHub.Infrastructure/Modbus/ModbusTcpLineClient.cs`): after a timeout, or
an answer that is not the expected length, it closes the connection and opens a new one for the
next request, so a late answer has nowhere to arrive. Codes 10 and 11 count as "no answer"; an
exception with a code from 1 to 8 counts as an answer and is reported per block.

## Example: a common serial server family

One widely sold family of DIN-rail and PoE RS485-to-Ethernet serial servers, per its vendor
documentation:

- transmits transparently by default;
- has a conversion protocol setting, "Modbus TCP <--> RTU", in the device settings of the
  vendor's configuration tool or web page; selecting it changes the device's port to 502;
- uses a storage-type Modbus mode by default and also offers a non-storage gateway mode;
- accepts several TCP clients at once as a TCP server.

Other vendors name the same things differently ("Modbus gateway", "protocol conversion",
"RTU master"). Look for the setting that mentions Modbus TCP and for the port changing to 502.

## Checklist for a new line

1. Give every meter its own Modbus address and the same baud rate, parity and stop bits.
2. Set the gateway's serial side to those settings.
3. Set the gateway to TCP server, Modbus TCP ↔ RTU conversion, pass-through (non-storage).
4. Note the port (502 after switching to conversion on most gateways).
5. Read one known register from each unit id with any Modbus TCP tool before configuring the hub:
   a voltage near the nominal mains voltage proves the mode, the serial settings, the address and
   the byte order in one go.
