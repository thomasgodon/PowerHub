# PowerHub

PowerHub reads energy meters over Modbus and publishes their values on MQTT, with Home Assistant
discovery. It runs as a small container next to an RS485-to-Ethernet gateway and needs nothing
but the gateway's address, the meters' Modbus addresses and a broker. A page of its own shows
every meter live.

> **Status: released.** Version 1.0.0 is everything specified in
> [`docs/epics/`](docs/epics/README.md): the hub reads the configured meters, publishes their
> values on MQTT with Home Assistant discovery and shows them on its dashboard. `latest` is the
> newest release; `unstable` is built from `main`.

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

- **Every value, every round.** All of them are read every `PollInterval`: once a second by
  default. On a slow line, `SlowPollInterval` can shorten the round: voltage, current, active,
  apparent and reactive power and the power factor are then still read every round; frequency,
  the energy counters and the demand values only that often (see "How the hub reads").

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
docker run -d --name powerhub --restart unless-stopped -p 8080:8080 ghcr.io/thomasgodon/powerhub:latest
```

The [dashboard](#dashboard) is then at `http://<that machine>:8080`. It has no login: see
"Keep it on a network you trust".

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
| `SlowPollInterval` | not set | not set: every value is read every round. Set to more than `PollInterval` (for example `00:00:10`): a meter's slowly changing values (energy counters, demand values) are read only that often, which shortens the round on a slow line |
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

Section `MqttOptions`: see [Home Assistant over MQTT](#home-assistant-over-mqtt).

### Dashboard

Section `DashboardOptions`: see [Dashboard](#dashboard).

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
- **Every value is read every round.** Whatever a meter offers is as fresh as `PollInterval`.
- **Unless you ask for fast and slow values.** With `SlowPollInterval` set, what changes from
  second to second (voltage, current, power) is still read every round, and what changes slowly
  (energy counters, demand values) once per `SlowPollInterval`, for one meter per round, keeping
  its last value in between. "Supported meters" says which values of a type are which. It is
  meant for a line that is too slow for its meters (see "Choosing `PollInterval`"). A meter that
  is reached for the first time, or again after being unavailable, is read completely at once.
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

| Baud rate of the line | Meters per one-second round, roughly | The same with `SlowPollInterval` set |
|---|---|---|
| 2400 (the meter's factory setting) | 1 | 2 |
| 4800 | 2 | 4 |
| 9600 | 4 | 8 |

"Roughly" because this counts the time on the wire only; the meter's and the gateway's own delays
come on top. When rounds keep taking longer than `PollInterval`, the values simply update slower
than configured. The dashboard shows how long a round takes, and the hub says so in its log,
once:

```text
Line line1: a round over its 4 device(s) takes about 3.4 s, longer than the poll interval of 1 s.
```

What helps, most effective first: raise the baud rate of the line (on every meter and on the
gateway's serial side); set `SlowPollInterval`, so that only the fast values are read every
round; spread the meters over two gateways; or accept a longer interval.

### When a meter is unavailable

The [dashboard](#dashboard) and the log say the same things, in the same words.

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

## Home Assistant over MQTT

Give the hub a broker (`MqttOptions__Host`) and Home Assistant finds every configured meter by
itself: one device per meter, named as in the hub's configuration, with the meter's values as
entities. Nothing has to be configured in Home Assistant beyond its MQTT integration on the same
broker. **Home Assistant 2025.6 or newer** is needed.

Everything else that reads MQTT can use the same topics.

### Options

Section `MqttOptions`. MQTT is on by default and does nothing until it has a broker.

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
| `TopicPrefix` | `powerhub` | the first part of every topic, and of every id in Home Assistant |
| `DiscoveryEnabled` | `true` | announce the meters to Home Assistant |
| `DiscoveryPrefix` | `homeassistant` | Home Assistant's discovery prefix, if you changed it there |
| `MinPublishInterval` | `00:00:01` | a meter's values are never published more often than this |
| `HeartbeatInterval` | `00:01:00` | a meter's values are published at least this often, also unchanged |

- **Two hubs on one broker need two topic prefixes** (and with them two client ids). Two clients
  with the same id disconnect each other in a loop. Anything that is not your real installation,
  such as a hub you try something with, gets its own prefix too: with the default prefix it would
  write its values into the real one's topics.
- **A broker that is down never slows the hub down.** The meters are read as usual; the hub
  tries the broker again after 1, 2, 4, 8, 16 and then every 30 seconds, and says once that it
  is down and once that it is back.
- **A password without TLS** is sent readable to the broker. The hub warns once when that broker
  is another machine than its own (`localhost`, a loopback address, `host.docker.internal`).
- **With TLS the broker's certificate must name the host you configured**, whether it is trusted
  through the system's certificate store or through `CaCertificatePath`.

### Topics

With the default prefixes, for a meter with the key `meter1`:

| Topic | Content | Retained |
|---|---|---|
| `powerhub/status` | `online` or `offline`: the hub itself | yes |
| `powerhub/meter1/availability` | `online` or `offline`: this meter | yes |
| `powerhub/meter1/state` | the meter's values, one JSON object | yes |
| `homeassistant/device/powerhub_meter1/config` | the announcement for Home Assistant | no |

- **Status.** `online` while the hub is connected. `offline` is also the hub's last will: the
  broker publishes it when the hub disappears without saying goodbye.
- **Availability.** `online` while the meter delivers values; `offline` from the start until its
  first answer, and again when nothing came from it for 10 seconds (or three poll intervals, if
  that is longer).
- **State.** Published when a value changed, at most once per `MinPublishInterval` and at least
  once per `HeartbeatInterval`, and not at all while the meter is offline: the last values stay
  on the broker, and the availability topic says that they are old.
- **The hub is read-only.** It accepts no commands. The only topic it subscribes to is
  `homeassistant/status`, to notice a restart of Home Assistant.

### The values of a meter

```json
{
  "voltage": 230.2,
  "current": 1.87,
  "active_power": 412,
  "power_factor": 0.957,
  "frequency": 50.01,
  "import_active_energy": 1234.567,
  "export_active_energy": 0
}
```

(Shortened: the object holds every key of the meter's type.)

| Key | Meaning | Unit | Enabled in Home Assistant |
|---|---|---|---|
| `voltage` | voltage | V | yes |
| `current` | current | A | yes |
| `active_power` | active power | W | yes |
| `apparent_power` | apparent power | VA | no |
| `reactive_power` | reactive power | var | no |
| `power_factor` | power factor, as a number from -1 to 1 | | yes |
| `frequency` | frequency of the supply | Hz | yes |
| `import_active_energy` | energy taken, counted up by the meter | kWh | yes |
| `export_active_energy` | energy given back, counted up by the meter | kWh | yes |
| `import_reactive_energy` | reactive energy taken | varh | no |
| `export_reactive_energy` | reactive energy given back | varh | no |
| `total_active_energy` | the meter's own total of active energy (see below) | kWh | no |
| `total_reactive_energy` | the meter's own total of reactive energy | varh | no |
| `total_power_demand` | average power over the meter's demand period | W | no |
| `max_total_power_demand` | the highest such average since the meter's last reset | W | no |
| `import_power_demand` | the same average, for power taken | W | no |
| `max_import_power_demand` | its highest value since the last reset | W | no |
| `export_power_demand` | the same average, for power given back | W | no |
| `max_export_power_demand` | its highest value since the last reset | W | no |
| `current_demand` | average current over the meter's demand period | A | no |
| `max_current_demand` | its highest value since the last reset | A | no |

- **A key is there or it is not.** A meter type that does not offer a value has no such key and
  no such entity. The keys of a type never change between two messages.
- **`null` means: not known right now.** The meter answered, but not for this value. It is never
  written as `0`. Home Assistant shows such an entity as *unknown*.
- **Unavailable is something else:** the meter delivers nothing (its availability topic says
  `offline`), or the hub is not connected (`powerhub/status` says `offline`). Home Assistant
  shows every entity of the meter as *unavailable* until both say `online`.
- **Numbers are rounded** to what a meter can resolve: W, VA, var and varh to whole numbers, V to
  one decimal, A and Hz to two, kWh and the power factor to three.
- **Keys are for good.** A key is never renamed or removed in a later version; new ones may be
  added.

### In Home Assistant

- **Seven entities are enabled, the others are there but disabled:** voltage, current, power,
  power factor, frequency, energy import and energy export. Enable another one on the device's
  page. (Home Assistant applies "disabled" only the first time it sees an entity.)
- **Energy dashboard: use energy import and energy export.** They only ever count up, which is
  what the dashboard needs. Do not use the *total*: depending on a setting of the meter it is
  import plus export or import minus export, so on a meter that sees both directions it either
  counts the exported energy as consumption or goes down. Which direction is "import" depends
  on how the meter is wired.
- **A meter that is switched off** when the hub starts is in Home Assistant all the same, as
  unavailable. Its serial number and software version appear with its first answer.
- **After a restart of Home Assistant** the hub announces its meters again within a few seconds.
  Nothing is kept on the broker for that, so a meter you delete in Home Assistant stays deleted
  until the hub announces it again (see below).
- **Entity ids** are Home Assistant's: it derives them from the device's and the entity's name,
  and you can rename them. The hub recognises its entities by ids of its own that hold the
  topic prefix and the key (`powerhub_meter1_voltage`), not by name.
- `DiscoveryEnabled=false` switches the announcements off. The topics stay as they are, for a
  setup that defines its sensors by hand or does not use Home Assistant.

### Replacing a meter, changing a key, removing a device

- **Replacing a meter.** Give the new meter the old one's Modbus address and leave the
  configuration alone: it is the same device in Home Assistant, with the same entities and their
  history. Only the serial number shown there changes. The new meter's counters start where that
  meter is, usually at zero; Home Assistant takes the drop as the start of a new count.
- **Changing a `Key` creates a new device.** The key is part of every topic and of every id.
  The old device stays behind, as described next.
- **Changing `TopicPrefix`** does the same for every meter at once.
- **Removing or disabling a device** makes the hub forget it. Two things stay behind, and the
  hub does not clean them up (it keeps no memory of earlier configurations):
  1. the device in Home Assistant: delete it on its page there;
  2. two retained messages on the broker: clear each by publishing an empty retained message to
     it, for example with Mosquitto's client:

     ```sh
     mosquitto_pub -h mqtt.example.com -r -n -t powerhub/meter1/state
     mosquitto_pub -h mqtt.example.com -r -n -t powerhub/meter1/availability
     ```

### Two layouts

Complete examples are in [`docs/examples/`](docs/examples/). Every host name and user name in
them is a placeholder.

- **The broker on the same machine as the hub**
  ([`broker-on-the-same-machine/`](docs/examples/broker-on-the-same-machine/)): one Compose file
  with the hub and a Mosquitto broker, a user per client and an access-control list. The hub
  reaches the broker by its service name, which it cannot tell from another machine: it logs its
  one warning about the unencrypted password although that password never leaves the machine.
- **The broker elsewhere, with TLS**
  ([`broker-elsewhere-with-tls/`](docs/examples/broker-elsewhere-with-tls/)): the hub alone,
  with `UseTls` and, for a broker with a certificate of your own, the CA to trust. A broker that
  runs next to Home Assistant on another machine is this layout; without TLS on that broker,
  leave `UseTls` off and accept the warning, or give the broker a certificate.

**What the hub needs on the broker**, and nothing more
([`acl`](docs/examples/broker-on-the-same-machine/mosquitto/acl) is Mosquitto's form of it):

| Access | Topic |
|---|---|
| write | `powerhub/#` |
| write | `homeassistant/device/+/config` |
| read | `homeassistant/status` |

A broker usually drops a message its access-control list does not allow without telling the
sender. If the hub says it is connected and nothing arrives, compare the list with
`TopicPrefix` and `DiscoveryPrefix`.

## Dashboard

The hub has a page of its own at `http://<the hub's machine>:8080`. It shows what the hub knows
at this moment, which makes it the place to look while you set up lines and meters. It needs no
broker and works with MQTT switched off.

- **At the top:** the hub's version, MQTT when it is switched on (*connected*, or greyed out
  while it is *connecting…* or *not configured*, which means no broker host is set; switched off,
  it is not shown) and whether the page itself is live.
- **Per line:** the gateway's address, *connected* or the reason why not, and how long the last
  round took against `PollInterval`, marked when the round does not fit (see
  "Choosing `PollInterval`").
- **Per meter:** its name, key, type and Modbus address; *available*, *unavailable* or *not
  reached yet*; voltage, current, power and the energy counters in large; every other value under
  "More values"; serial number, firmware and when it last answered.

What the page will not do:

- **Show a zero for something the hub does not know.** An unknown value is a dash.
- **Show old numbers as if they were live.** A meter that stopped answering keeps its last values,
  greyed out, with since when and why. When the page loses the hub, it says so and greys out
  everything until the connection is back; it reconnects by itself.
- **Ask another host for anything.** The page is one file that comes from the hub, so it works on
  a network without internet access.

It follows the light or dark setting of your system until you choose one with the button; the
choice is remembered in that browser. It is usable on a phone.

### Options

Section `DashboardOptions`.

| Setting | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | serve the dashboard. When `false` the hub listens on no port at all |
| `Port` | `8080` | the port the hub listens on, on all interfaces; 1 to 65535 |

In a container `Port` is the port *inside* the container. Publish it with `-p 8080:8080` (Compose:
`ports: ["8080:8080"]`); for another port on your machine change the left number
(`-p 9000:8080`) and leave the option alone. Set `Port` itself when the container uses the host's
network, or when the hub runs outside a container.

### Keep it on a network you trust

The page has **no login**. Nothing can be changed through it, but whoever reaches the port can
read the meters' values and names and the gateways' addresses.

- Publish the port only where you want it read: `-p 127.0.0.1:8080:8080` for this machine alone,
  or the address of one network interface instead.
- To protect it, put it behind the reverse proxy you already use for that. The live values are a
  long-running response (Server-Sent Events): the proxy must not buffer it or cut it off after a
  few seconds.
- To do without it: `DashboardOptions__Enabled=false`. The hub then opens no port.

### Health check

The image has a Docker health check, so `docker ps` and tools such as Dockhand or Portainer show the
container as *healthy* or *unhealthy*. Every 30 s it runs the hub's own probe
(`dotnet PowerHub.dll --healthcheck`), which asks `GET /health` on the dashboard port: 200 `healthy`,
or 503 with the name of the loop that stalled.

- **Healthy** means that the hub answers and that the polling loop of every line moved in the last 2 minutes (or three
  times its normal pause, if that is longer).
- **Something that is offline does not make the hub unhealthy.** The dashboard shows that. It is on
  purpose: a reverse proxy such as Traefik does not route to an unhealthy container, and the
  dashboard would be gone just when you need it.
- With `DashboardOptions__Enabled=false` there is no port to ask, and the check always passes.
- Docker only reports the state; it does not restart an unhealthy container by itself.
- A hub without any line is healthy.

### What is served

| Address | What it is |
|---|---|
| `GET /` | the page |
| `GET /events` | the hub's state as a stream of events, for the page |
| `GET /api/snapshot` | the same state once, as JSON |
| `GET /health` | whether the hub itself runs, for the health check |

Nothing else is served, and nothing accepts data.

**`/api/snapshot` and `/events` are not an interface to build on.** They exist for the page, and
their content changes with the page, in any release. To read the hub's values from another
program, use [MQTT](#home-assistant-over-mqtt): its topics and keys are kept stable.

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
