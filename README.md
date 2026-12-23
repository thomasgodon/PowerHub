# PowerHub

PowerHub reads energy meters over Modbus and publishes their values on MQTT, with Home Assistant
discovery. It runs as a small container next to an RS485-to-Ethernet gateway and needs nothing
but the gateway's address, the meters' Modbus addresses and a broker.

> **Status: under construction.** The project is being built in the steps described in
> [`docs/epics/`](docs/epics/README.md). This version reads the configured meters and publishes
> their values on MQTT with Home Assistant discovery; the dashboard follows. Until
> the first release there is no `latest` image; `unstable` is built from `main`.

## Supported meters

| Type | Meter | Phases |
|---|---|---|
| `SDM120M` | Eastron SDM120 Modbus | 1 |

### Eastron SDM120M

Every measurement the meter's Modbus protocol document lists:

| Value | Unit |
|---|---|
| Voltage | V |
| Current | A |
| Active power | W |
| Apparent power | VA |
| Reactive power | var |
| Power factor | |
| Frequency | Hz |
| Import active energy, export active energy | kWh |
| Import reactive energy, export reactive energy | varh |
| Total active energy | kWh |
| Total reactive energy | varh |
| Total, import and export power demand, and the maximum of each | W |
| Current demand and its maximum | A |

Plus the meter's serial number, model code and software version.

- **Fast and slow.** Voltage, current, active, apparent and reactive power and the power factor
  are read every `PollInterval`. Frequency, the energy counters and the demand values are read
  every `SlowPollInterval` (see "How the hub reads").

- **Import, export and total energy.** Import and export are what they say. What the meter's
  *total* means depends on a setting of the meter (its measurement mode): import only, import
  plus export (the factory setting), or import minus export. For anything you want to add up,
  use import and export.
- **Units.** Values are in the meter's units, except reactive energy: the meter counts in kvarh,
  the hub reports varh.
- **Sign of power.** As the meter reports it. Which direction is positive depends on how the
  meter is wired.
- A value the hub does not have is reported as unknown, never as zero.

## Run it

The image is built for `linux/amd64` and `linux/arm64` (for example a Raspberry Pi with a 64-bit
operating system).

```sh
docker run -d --name powerhub --restart unless-stopped ghcr.io/thomasgodon/powerhub:latest
```

Or with Compose: copy [`compose.example.yaml`](compose.example.yaml) to `compose.yaml`, adjust it
and run `docker compose up -d`.

### Image tags

| Tag | What it is |
|---|---|
| `latest` | the newest release |
| `1.2.3` | that release |
| `unstable` | the newest build of the `main` branch; for trying a change before it is released |

The hub logs its own version at start: the release number, or `0.0.0-unstable.g<commit>` for an
unstable image.

## Configuration

The image contains an `appsettings.json` with every setting at its default. There are two ways to
change a setting:

- **Environment variables.** The name is the path of the setting with `__` (two underscores)
  between the levels: the setting `Host` in the section `MqttOptions` is `MqttOptions__Host`.
- **A configuration file.** Mount a file of your own as `/app/appsettings.Production.json`. It is
  read on top of the image's file, so it only needs to hold what you change.

### Lines and devices

A **line** is one RS485-to-Ethernet gateway and the RS485 bus behind it. A **device** is one
meter on that bus. Section `PowerHubOptions`:

```json
{
  "PowerHubOptions": {
    "Lines": [
      {
        "Name": "line1",
        "Host": "gateway.example.lan",
        "Port": 502,
        "Devices": [
          { "Key": "meter1", "Name": "Meter 1", "Type": "SDM120M", "UnitId": 1 },
          { "Key": "meter2", "Name": "Meter 2", "Type": "SDM120M", "UnitId": 2 }
        ]
      }
    ]
  }
}
```

Line:

| Setting | Default | Meaning |
|---|---|---|
| `Name` | required | shown in logs and on the dashboard; unique |
| `Enabled` | `true` | a disabled line is not connected to |
| `Protocol` | `ModbusTcp` | the only value in this version (see "The gateway") |
| `Host` | required when enabled | the gateway's host name or address |
| `Port` | `502` | |
| `PollInterval` | `00:00:01` | how often the line's meters are read; at least `00:00:00.1` |
| `SlowPollInterval` | `00:00:10` | how often a meter's slowly changing values (energy counters, demand values) are read; the same as `PollInterval`, or shorter, reads everything every time |
| `ResponseTimeout` | `00:00:01` | how long to wait for one answer; at least `00:00:00.1` |
| `OfflineRetryInterval` | `00:00:30` | how often a meter that has stopped answering is tried again |
| `Devices` | none | |

Device:

| Setting | Default | Meaning |
|---|---|---|
| `Key` | required | the meter's name inside the hub: 1 to 32 characters, lower-case letters, digits and `_`; unique in the whole hub |
| `Name` | the key | what you call the meter |
| `Type` | required | a type from "Supported meters"; upper or lower case |
| `UnitId` | required | the meter's Modbus address, 1 to 247; unique on its line |
| `Enabled` | `true` | a disabled device is not read |

**Choose the key with care.** It becomes part of every MQTT topic and of the device's identity in
Home Assistant. Changing it later creates a new device there.

**A mistake stops the hub.** The configuration is checked once, at start. If something is wrong
the hub lists every problem, each with the entry it is in, and exits:

```text
PowerHub cannot start: the configuration is not valid.
  - Lines[0] (line1).Devices[1] (meter2): UnitId 1 is already used by meter1.
```

**Lists and environment variables.** An entry of a list is addressed by its position, counted
from 0: `PowerHubOptions__Lines__0__Devices__1__UnitId=2`. Values from the environment and from
a file are merged *by position*, which gets confusing quickly. For anything beyond a single line,
put the lines in a configuration file and mount it (the Compose example shows how).

### MQTT

Section `MqttOptions`. MQTT is on by default and does nothing until it has a broker: giving
`MqttOptions__Host` is enough.

| Setting | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | switch for the whole MQTT output |
| `Host` | none | the broker. Without it the hub runs without MQTT and says so once in its log |
| `Port` | `1883`, or `8883` with `UseTls` | |
| `Username`, `Password` | none | the password is never written to the log |
| `UseTls` | `false` | encrypt the connection; the broker's certificate is always checked |
| `CaCertificatePath` | none | a private CA to trust (a PEM or DER file), for a broker with a self-signed certificate |
| `AllowUntrustedCertificates` | `false` | last resort: encrypts, but no longer proves who the broker is |
| `ClientId` | the topic prefix | must be unique on the broker |
| `TopicPrefix` | `powerhub` | the first part of every topic |
| `DiscoveryEnabled` | `true` | publish Home Assistant discovery |
| `DiscoveryPrefix` | `homeassistant` | |
| `MinPublishInterval` | `00:00:01` | a meter's values are never published more often than this |
| `HeartbeatInterval` | `00:01:00` | a meter's values are published at least this often, also unchanged |

- **Two hubs on one broker need two topic prefixes** (and with them two client ids). Two clients
  with the same id disconnect each other in a loop. Anything that is not your real installation,
  such as a hub you try something with, gets its own prefix too: with the default prefix it would
  write its values into the real one's topics.
- **A broker that is down never slows the hub down.** The meters are read as usual; the hub
  tries the broker again after 1, 2, 4, 8, 16 and then every 30 seconds, and says once that it
  is down and once that it is back.
- **`<TopicPrefix>/status`** is `online` while the hub is connected and `offline` otherwise,
  retained. `offline` is also the hub's last will: the broker publishes it when the hub
  disappears without saying goodbye.
- **`<TopicPrefix>/<key>/availability`** is `online` while that meter delivers values and
  `offline` otherwise, retained: from the start until its first answer, and again when nothing
  came from it for 10 seconds (or three poll intervals, if that is longer).
- **`<TopicPrefix>/<key>/state`** holds the meter's values as one JSON object, retained. It is
  published when a value changed, at most once per `MinPublishInterval` and at least once per
  `HeartbeatInterval`, and not at all while the meter is offline: the last values stay on the
  broker, and the availability topic says that they are old. A value the hub does not have is
  `null`, never `0`.
- **Home Assistant** (2025.6 or newer, with the MQTT integration on the same broker) finds every
  configured meter by itself, as a device with the meter's values as entities. A meter that has
  not answered yet is there too, as unavailable. Its serial number and software version follow
  with its first answer. After a restart of Home Assistant the hub announces the meters again
  within a few seconds. `DiscoveryEnabled=false` switches this off; the topics above stay.
- **A password without TLS** is sent readable to the broker. The hub warns once when that broker
  is another machine than its own (`localhost`, a loopback address, `host.docker.internal`).

### The gateway

The hub speaks **Modbus TCP**. Most RS485-to-Ethernet gateways ship in a *transparent* mode that
passes serial bytes through unchanged, which is a different protocol. Set the gateway to its
**Modbus TCP to RTU** conversion mode (the port usually becomes 502), without caching or
"storage" of values if it offers that choice, and set its serial side to the baud rate, parity
and stop bits of the meters. Every meter on a line needs its own Modbus address and the same
serial settings.

### How the hub reads

- **One meter at a time per line.** An RS485 bus carries one request at a time, so the meters of
  a line are read one after another, in the order of the configuration. One pass over a line's
  meters is a *round*; rounds start one `PollInterval` apart.
- **Lines are independent.** Each line has its own connection and its own rounds. A gateway that
  is switched off does not slow down another line.
- **Fast and slow values.** What changes from second to second (voltage, current, power) is read
  every round. What changes slowly (energy counters, demand values) is read once per
  `SlowPollInterval`, for one meter per round, and keeps its last value in between. "Supported
  meters" says which values of a type are which. That split is what makes a one-second round
  possible on a serial line. A meter that is reached for the first time, or again after being
  unavailable, is read completely at once.
- **A meter that does not answer costs one `ResponseTimeout`** in that round and no more; the
  other meters are read as usual.
- **After three rounds without an answer a meter is unavailable.** From then on it is asked once
  per `OfflineRetryInterval` instead of every round, so a meter that is switched off costs the
  line one timeout every 30 seconds, not one per second. Its first answer makes it available
  again at once. The log says once that it went and once that it is back.
- **A meter says who it is** when it is first reached and again when it comes back: serial
  number, model code and software version, as far as its type offers them. A meter that does not
  answer that question is read all the same. If the model code is not the one its `Type`
  reports, the hub warns once: the wrong type may be configured.
- **A gateway that cannot be reached is retried for ever**, after 1, 2, 4, 8, 16 and then every
  30 seconds. The log says once that the line is down and once that it is back.

#### Choosing `PollInterval`

A serial line is slow, and a round takes the same time whatever interval you configure: the
number of meters on the line times the time one meter needs. At a low baud rate that is more than
you might expect; many meters ship at 2400 baud, where a full read of one meter takes most of a
second and its fast values alone a third of one. How many meters fit on one line with the default
interval of one second, for the SDM120M:

| Baud rate of the line | Meters per one-second round, roughly |
|---|---|
| 2400 (the meter's factory setting) | 2 |
| 4800 | 4 |
| 9600 | 8 |

"Roughly" because this counts the time on the wire only; the meter's and the gateway's own delays
come on top. When rounds keep taking longer than `PollInterval`, the values simply update slower
than configured, and the hub says so in its log, once:

```text
Line line1: a round over its 4 device(s) takes about 3.4 s, longer than the poll interval of 1 s.
```

What helps, most effective first: raise the baud rate of the line (on every meter and on the
gateway's serial side), spread the meters over two gateways, or accept a longer interval.

### When a meter is unavailable

| What you see | Likely cause |
|---|---|
| The line has no connection: "connection refused" | wrong port, or the gateway is not set up as a TCP server |
| The line has no connection: "connection timed out", "host unreachable", "host name not found" | wrong `Host`, or the gateway is off or on another network |
| The line connects, **no** meter answers | the gateway is in transparent mode instead of Modbus TCP to RTU; or its serial settings (baud rate, parity, stop bits) are not the meters'; or the RS485 wiring |
| One meter does not answer, others do | that meter: wrong `UnitId`, no power, or its A and B wires swapped |
| A meter answers, but a block is "answered with exception 2" | this meter does not know some of the registers its type reads; its other values are still published |
| A warning about the model code | another meter type sits at that address than the `Type` in the configuration |
| Values that never change, from a meter that is off | the gateway answers from its own memory ("storage" mode); switch that off |

Two masters on one line (a second hub, a configuration tool that is still polling) make every
round slower and, in transparent mode, corrupt each other's requests.

## Build from source

Needs the .NET 10 SDK.

```sh
dotnet build PowerHub.slnx
dotnet test PowerHub.slnx
dotnet run --project PowerHub
```

For local settings create `PowerHub/appsettings.development.json`. It is ignored by git and is
not copied into the image.

To build the image yourself:

```sh
docker build -t powerhub .
```

## Licence

[MIT](LICENSE).
