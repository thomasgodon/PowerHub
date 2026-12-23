# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A .NET 10 service that reads **energy meters over Modbus TCP** (meters on an RS485 line behind an RS485-to-Ethernet gateway) and publishes their values on **MQTT with Home Assistant discovery**, with a **read-only web dashboard**. It runs as a long-lived container; the image is built for `linux/amd64` and `linux/arm64`.

The project was built in the steps specified in `docs/epics/` (start with `docs/epics/README.md`: the four epics, their order and the rules for every story). **All four epics are built: epic 1** (the solution, the image, the workflow) **and epic 2** (configuration of lines and devices with validation, the reading model, the driver abstraction and the SDM120M driver, the Modbus TCP line client, polling and the meter board, availability and identification, fast and slow blocks) **and epic 3** (MQTT: options, topics, last will, reconnecting; the quantity catalogue and the state document; availability and state per device; Home Assistant discovery; the README's MQTT section and the examples). **and epic 4** (the dashboard: the snapshot and its feed, the shared quantity catalogue, the listening port and the three endpoints, the page, the README's dashboard section). When behaviour changes, update this file in the same change and describe what the code does.

## Rules that always apply

- **This repository is public.** Everything committed (code, comments, tests, documentation, examples, the epics) is written for any user of the hub, not for one installation. **Never put a real host name, address, unit id, serial number, credential or site layout in a committed file.** Use `gateway.example.lan`, `mqtt.example.com` and made-up meter keys such as `meter1`. Real values belong in `PowerHub/appsettings.development.json` (ignored by git and by the image build) or in environment variables.
- **No test needs hardware.** Not a meter, not a gateway, not a broker. Meters are tested from raw register blocks, MQTT against a fake connection, time through `FakeTimeProvider`.
- **Register addresses come from the vendor's document**, through the `power-meter-modbus` skill. It lives in the plugin marketplace `thomasgodon/claude-skills` (`/plugin marketplace add thomasgodon/claude-skills`, `/plugin install power-meter-modbus@thomasgodon`; source in `plugins/power-meter-modbus/` there), not in this repository. Look a register up there before writing or reviewing code that contains one; a register in code that is not in the skill's reference file is a defect in one of the two. A new meter type starts with a reference file (`references/adding-a-meter.md` in the skill), which is a change in that repository; it is public as well, so the same rule about real values applies.
- **Unknown is never zero.** A value the hub does not have is `null` through every layer and output.
- **Documentation changes with the code.** `README.md` (the user's view), this file (the contributor's view) and the epic are updated in the same change as the behaviour they describe; the skill, in its own repository, in the same piece of work.
- **Topics, JSON keys, option names and unique ids are a public interface** from the first release on: adding one is fine, renaming or removing one needs a major version.

## Commands

All commands use PowerShell. Run from the repo root.

```powershell
dotnet build PowerHub.slnx                 # build (warnings are errors)
dotnet test PowerHub.slnx                  # run the tests
dotnet run --project PowerHub              # run locally (launchSettings selects DOTNET_ENVIRONMENT=development)
docker build -t powerhub:test .            # build the image for this machine's platform
docker build --platform linux/arm64 -t powerhub:arm64 .   # cross-build for arm64
```

No linter is configured: `dotnet build` and `dotnet test` are the verification steps.

## Solution layout

Four projects and a test project. Dependency direction is **Domain ← Application ← Infrastructure ← Host**; `LayeringTests` fails, by name, on a reference against it and on an adapter library in an inner layer.

- **`PowerHub.Domain`** — what a meter and a reading are: `MeterQuantity` (+ its `MeterUnit`), `MeterReading`, `MeterIdentity`, `MeterKey`. No package or project references.
- **`PowerHub.Application`** — the options (`Options/`), the driver port and registry (`Meters/`), the line client port (`Lines/`), the meter board (`Board/`), polling (`Polling/`), the quantity catalogue (`Quantities/`), the dashboard's snapshot and feed (`Dashboard/`) and what an output says about itself (`Outputs/`). References the domain only. Holds `HubVersion`.
- **`PowerHub.Infrastructure`** — the adapters: the meter drivers (`Meters/<vendor>/`), Modbus TCP (`Modbus/`), MQTT (`Mqtt/`). The only project that references their libraries.
- **`PowerHub`** — the host and composition root (`Microsoft.NET.Sdk.Web`): `Program.cs`, `PowerHubHost`, `appsettings.json`, the dashboard's endpoints (`Dashboard/`) and page (`wwwroot/index.html`).
- **`PowerHub.Tests`** — xUnit. Hand-written fakes; **no mocking library**.

Conventions:

- `Directory.Build.props` sets the target framework, nullable, implicit usings, warnings-as-errors and the default version for every project. A project file only holds what is specific to it.
- Each of Application and Infrastructure exposes its registration in `Extensions/ServiceCollectionExtensions.cs`: `AddApplication()`, `AddDashboard()` (called by the host only when the dashboard is switched on) and `AddInfrastructure(configuration)`. Nothing else knows how a layer is wired.
- **`PowerHubHost.Build(builder)` is the composition root.** `Program.cs` calls it with the real builder; tests call it with a builder whose configuration they control. Wiring goes there, not into `Program.cs`, so that what starts in a container is what the tests start.
- The service provider validates on build (`ValidateOnBuild`, `ValidateScopes`): a service that cannot be constructed stops the hub at start.
- **No mediator library.** Where one part tells several others something, it is an interface and a loop with a try/catch per receiver.
- Types are `internal` unless something outside the assembly needs them. The test project sees the internals of all four projects through `InternalsVisibleTo`.
- Time comes from an injected `TimeProvider`, never from `DateTime.Now`.

### Listening on a port

The host is a web application: the dashboard is served by Kestrel. `PowerHubHost.Build` reads `DashboardOptions` from the configuration before the provider exists and decides:

- **Enabled:** `ConfigureKestrel` with `ListenAnyIP(Port)`. The port comes from the option and from nothing else (not from `ASPNETCORE_URLS`; the image clears the base image's `ASPNETCORE_HTTP_PORTS`). The endpoints are mapped and `Dashboard listening on http://*:<port>` is logged once the host has started.
- **Disabled:** the hub must open **no** port. `NoListeningServer` is registered as the `IServer`, after the builder's own Kestrel registration, so it is the server the host starts. An empty URL list is not enough: Kestrel without an address binds its default port. No endpoint is mapped. `DefaultConfigurationTests.With_the_dashboard_switched_off_the_hub_listens_on_no_port` and `DashboardEndpointTests.Switched_off_…` guard it.

**No test opens a port to the network.** Every test builder calls `builder.WebHost.UseTestServer()` (the in-memory server of `Microsoft.AspNetCore.TestHost`; `app.GetTestClient()`), which replaces Kestrel because it is registered last. The few tests about the port itself use the internal overload `PowerHubHost.Build(builder, listenOn: IPAddress.Loopback)` with a free port; the hub itself always listens on every interface. A test that builds the hub from a plain builder **and starts it** would bind port 8080 for real: do not write one.

### `DefaultConfigurationTests`

Builds and starts the hub's real wiring from the committed `appsettings.json` (copied to the test output as `committed/appsettings.json`) and from no configuration at all. Every option must therefore bind from its committed default **and** from nothing. Extend this test when a story adds options.

## Readings, quantities and drivers

- A **quantity** (`MeterQuantity`) is one kind of measured value with one fixed unit (`MeterQuantityExtensions.Unit`): V, A, W, VA, var, Hz, kWh, **varh**, none. The list is the union of what the drivers offer. A new kind of value is a new enum member, never a new meaning for an existing one.
- A **reading** (`MeterReading`) is immutable and keeps three cases apart: a value; offered but **unknown** (`null`); **not offered** (absent, `TryGet` returns `false`). A non-finite number is stored as unknown. Outputs iterate over what a meter offers and never mention a meter type.
- A **driver** (`IMeterDriver`, application layer; implementations in `PowerHub.Infrastructure/Meters/<vendor>/`) is **pure**: no I/O, no state. It states its type name, manufacturer, model, offered quantities, the `RegisterBlock`s to read (table, zero-based start, count, `Fast` or `Slow` cadence), the identification blocks and the model code it expects; and it decodes one block of raw bytes (wire order, two per register) at a time. The driver converts to the hub's units; nothing after it does.
- `MeterDriverRegistry` finds a driver by the `Type` option without regard to case; two drivers for one type throw at start. A driver is registered with one `AddSingleton<IMeterDriver, …>()` line in `AddInfrastructure`.
- **`Sdm120mDriver`** (Eastron SDM120 Modbus): 21 input-register floats (big-endian, high word first) in four blocks: A `0x0000`×32 fast; B `0x0046`×26, C `0x0102`×8, D `0x0156`×4 slow. Every block starts at an even address with an even count (the meter rejects anything else). The three reactive energies are converted from the meter's kvarh to varh. Identification: holding `0xFC00` (serial, unsigned 32-bit), `0xFC02` (meter code, expected `0020`), `0xFC03` (software version), each read on its own; code and version are shown as four hex digits.
- Tests: `Sdm120mDriverTests` writes the register map out a **second time** on purpose and decodes every quantity from a block filled with address-derived values, so an off-by-one cannot hide; it includes the vendor document's own example (`43 66 33 34` → 230.2 V). `MeterDriverRegistryTests.Every_registered_driver_decodes_exactly_what_it_offers` runs over every driver the hub registers: a new driver is covered by it automatically, and still needs its own map test.

> **Adding a meter type:** reference file in the skill first (in `thomasgodon/claude-skills`), then the driver and its registration, its map test, the README's supported-meters section; for a new quantity also a row in both catalogues (`QuantityCatalogue` and `MqttQuantityCatalogue`, see "MQTT") and in the README's key table. The dashboard needs nothing: it shows whatever the type offers (see "Dashboard" for when it does need something).

## Lines

- **`ILineClient`** (application layer, `Lines/`) reads one `RegisterBlock` from a unit id and returns a `BlockReadResult`: `Success` with the bytes in wire order, `NoAnswer`, `DeviceException` (with its code) or `ConnectionFailed`, each failure with a short `Problem` text for a person. It throws only on cancellation and on defects. One client per line, used by one caller (not thread-safe); `ILineClientFactory` creates it from a `LineOptions`.
- **`ModbusTcpLineClient`** (`PowerHub.Infrastructure/Modbus/`) is the implementation. `FluentModbusConnector` / `FluentModbusConnection` are the only code that touches FluentModbus, behind `IModbusConnector` / `IModbusConnection`. It connects on the first read.
- **The connection is replaced after anything but a clean answer** (registers or an exception response with code 1 to 8). FluentModbus does not compare a response's transaction number and unit id with the request's, so on a re-used connection the late answer of a request that timed out would be taken for the next request's answer: one meter's values published as another's. Do not "optimise" this into keeping the connection after a timeout.
- **Gateway exceptions 10 and 11 are `NoAnswer`**, not `DeviceException`: the gateway is saying that the meter stayed silent. An answer of the wrong length is `NoAnswer` as well.
- The socket is opened by the hub (`TcpClient.ConnectAsync` with a host name, a 5 s limit and cancellation) and handed to the library with `Initialize`; the stream's read timeout is `ResponseTimeout`.
- Tests: `ModbusTcpLineClientTests` runs the real library against **`FakeModbusServer`**, a Modbus TCP server on the loopback interface that a test scripts per request (registers, exception, silence, close) and can stop and start. It stands in for a gateway; it is not hardware.

## Polling and the meter board

Data flow: **options → `HubLayout` → one `LinePoller` per line → `MeterBoard` → observers (the outputs)**.

- **`HubLayout`** (`Board/`) is the installation as the hub works with it: enabled lines, enabled meters, each meter's driver and its `MeterInfo`. Built once from the validated options. The board and the pollers both start from it. A disabled line or device does not exist beyond this point.
- **`MeterBoard`** (`IMeterBoard` for readers) holds a `MeterState` per meter (info, identity, latest reading, available, last answered, problem) and a `LineState` per line (connected, last round duration, problem). It is filled from the layout at construction, so every configured meter is on it as "not yet reached" before the first round. States are immutable records; a change is a new record.
- **The pollers are the only writers** (`MeterBoard.Update` / `UpdateLine`, internal). A change that changes nothing is not announced.
- **Observers** (`IMeterBoardObserver`) are the outputs. Register one in DI as `IMeterBoardObserver`; `PollingService` subscribes them all in `StartAsync`, before the first round. They are called on a poll loop's thread, outside the board's lock, each in its own try/catch (a failing observer is logged once until it works again). **An observer must return quickly**: one that needs I/O takes a note and works on its own thread.
- **`LinePoller`** (`Polling/`): `RunRoundAsync` gives every meter of the line a turn, in configuration order, one request at a time; `RunAsync` repeats rounds until cancelled and then disposes the line client. Rules, each pinned in `LinePollerTests`:
  - the first block without an answer ends that meter's turn (one timeout, not one per block); blocks not read are unknown;
  - an exception response is an answer: that block's quantities are unknown, the other blocks are read, logged once per meter and block until it goes away;
  - a meter that did not answer at all keeps its last reading on the board and gets a `Problem`;
  - **availability** (`AvailabilityTests`): after `RoundsUntilUnavailable` (3) rounds in a row without an answer a meter is unavailable and is asked once per `OfflineRetryInterval`; its first answer makes it available at once. A failure caused by the line counts too, but is not logged per meter (the line's warning covers it), and when the line is back every meter is asked at once;
  - **identification** (`IdentificationTests`): read once per appearance (first contact, and again after being unavailable), right after the meter's first answered block and stored in the same board update as that turn's reading. Not before the first block: an absent meter must cost one timeout. What cannot be read stays unknown and is not retried every round; a model code other than the driver's `ExpectedModelCode` is warned about once;
  - **fast and slow blocks** (`FastAndSlowBlockTests`): **by default (`SlowPollInterval` not set) every block is read every round**: every value is as fresh as `PollInterval`. The split is opt-in, for a line too slow for its meters. With a `SlowPollInterval` longer than `PollInterval`: `Fast` blocks every round; `Slow` blocks once per `SlowPollInterval`, for **one meter per round** (`ChooseSlowReader`: the one that waited longest; a meter that reads everything is that round's one). A meter's first turn and its first turn after being unavailable read everything. Slow values are carried in every reading in between (`PolledMeter.Values` persists across rounds). A failed slow block is unknown until the next slow read, and the meter's `Problem` names it every round until then (`BlockProblems`). A missed round stores no reading and loses nothing; becoming unavailable clears every value. `SlowPollInterval` ≤ `PollInterval` is the same as not set;
  - `ConnectionFailed` ends the round for the line: the remaining meters fail without being asked;
  - an unexpected exception in a meter's turn is recorded for that meter and logged once; it never ends the round, and nothing ends the loop;
  - the next round starts one `PollInterval` after the start of this one, or at once when the round took longer; while the line is down, attempts are spaced by `BackOff` (1, 2, 4, 8, 16, 30 s) when that is longer;
  - line down / back up is logged by transition; `OverrunMonitor` reports rounds that *keep* overrunning, once.
- **`PollingService`** (a `BackgroundService`) creates the pollers and their line clients in `StartAsync` and runs each poller on its own task. A line without enabled devices gets no client. No line at all: one warning, and the hub keeps running.
- **Testing polling.** `PollingRig` (tests, `Fakes/`) is one line with `FakeMeterDriver` meters, a `FakeLineClient`, a `FakeTimeProvider`, the real board and the real poller. The fake line advances the fake clock itself (an answer takes `AnswerTime`, silence takes `Timeout`), so `rig.Round()` runs synchronously and every moment is exact. **The rig sets no `SlowPollInterval`**, like the hub (every block every round); pass `slowPollInterval` to test the fast and slow rhythm. Assert on `rig.Client.Trace` (`"1:A"` = unit 1, block A) and on request times. Tests that need the running loop (`PollingServiceTests`) use real threads and `Eventually.Holds`, and assert what happens, not when. `HubEndToEndTests` runs the whole hub against `FakeModbusServer` on a real clock, once with MQTT against `LoopbackMqttBroker`.

## MQTT

Everything is in `PowerHub.Infrastructure/Mqtt/`; the contract (topics, payloads, options) is `docs/epics/2026-12-23-03-mqtt-home-assistant.md`, section 4. Data flow: **board → `MqttOutput` (a note per device) → wake → `MqttPublisherService` → `MqttSession` → `IMqttConnection`**.

- **MQTT never blocks a poll.** `MqttOutput` is the board observer: it stores the newest `MeterState` per device and when its newest reading arrived (one slot per device, no queue), sets the `WakeSignal` and returns. It is also the `IOutputStatus` (application layer, `Outputs/`) that the dashboard shows: enabled, active (enabled **and** a host), connected.
- **`MqttPublisherService`** owns the connection: connects with the last will (`P/status` = `offline`, retained), runs one `MqttSession` per connection, reconnects after `MqttBackoff` (1, 2, 4, 8, 16, 30 s), says `offline` and disconnects on shutdown (bounded, never throws). An outage is logged once, not per attempt. Disabled → one information line; no host → one warning; an unreadable CA file → one error; in each case the rest of the hub runs.
- **`MqttSession`** is what the hub does on one connection. It has no thread and no timer: the service calls it (`StartAsync`, `HandleMessageAsync`, `TickAsync`, `StopAsync`), one call at a time, at least every `TickInterval` (250 ms). A new session per connection means "already sent" starts empty after a reconnect.
- **`IMqttConnection`** is the hub's own slice of an MQTT client. **`MqttNetConnection` is the only class that references MQTTnet.** It turns a refused connect (the library returns a result code, it does not throw) into an exception.
- **One catalogue, in two parts.** `QuantityCatalogue` (application layer, `Quantities/`) has a row per `MeterQuantity` with its key and name; unit and decimals follow from the quantity's `MeterUnit`, and `Round` is the one rounding every output uses. `MqttQuantityCatalogue` adds what only MQTT needs (Home Assistant device class and state class, enabled by default) to those rows, in their order. The state document and the discovery message are both built from it, the dashboard's snapshot from the shared part. `QuantityCatalogueTests` and `MqttQuantityCatalogueTests` write both tables out a second time and fail, naming the quantity, when a quantity of the domain or of a registered driver has no row. **A new quantity needs a row** in the same change, **and a row in the README's key table** ("The values of a meter").
- **The README is held against the code** (`ReadmeMqttTests`, reading the README copied to the test output as `committed/README.md`): its key table against the catalogue (key, unit, enabled, in order), its options table against `MqttOptions`' settable properties, its topics table against `MqttTopics`. A new MQTT option or quantity fails the build until the README has it. The tests find the tables by their headings (`## Home Assistant over MQTT`, `### Options`, `### Topics`, `### The values of a meter`): rename a heading and the test together.
- **Examples** for users are in `docs/examples/` (Compose files for two layouts, a Mosquitto configuration and access-control list). They are not tested: when a topic or an option they use changes, change them too. The Mosquitto example was run once by hand against the hub's image (Mosquitto 2.1): that version refuses a password file that its own user does not own, hence the `chown` step in the example's instructions.
- **`MqttStateDocument.Build`** turns a reading into the flat JSON of the state topic: the meter type's quantities in catalogue order, a value rounded half away from zero to its unit's decimals (through `decimal`, so 1.005 A is 1.01 A; `-0` is written as `0`), **`null` for unknown, no key for not offered**. Same values, same text: publishing compares text.
- **Availability and publishing are pure functions** the session only calls. `DeviceAvailability.IsOnline`: a reading arrived within `max(10 s, 3 × the line's PollInterval)`; measured by the MQTT side itself from arrival times (`MqttDeviceSnapshot.ReadingReceivedAt`, which a board change without a new reading does not move), not from the board's `Available`. `StatePublishPolicy.ShouldPublish`: text differs, at most once per `MinPublishInterval`, at least once per `HeartbeatInterval`, never while offline. Per tick and device, in configuration order: availability when it changed (QoS 1, retained; `offline` on a connection's first tick replaces a stale retained `online`), then the state (QoS 0, retained).
- **Discovery** (`MqttDiscoveryDocument.Build`, pure; Home Assistant device-based discovery, one message per device, QoS 1, **not retained**). The session sends a device's message when its `DiscoveryInput` (the `MeterInfo`, serial number, firmware) differs from what this connection last sent: that one rule covers first time, identity became known and meter replaced. It never waits for a reading. Home Assistant's birth message (`<DiscoveryPrefix>/status` = `online`, the only subscription) schedules every device again after its own `BirthDelay` (random 1 to 5 s; a property so that tests fix it). After a device's discovery: `P/status`, its availability and, when online, its state again, in the same tick. `DiscoveryEnabled=false`: no subscription, nothing under the discovery prefix. **Ids hold the topic prefix and the key, never a serial number; the hub never sets an entity id.** The minimum Home Assistant version is 2025.6 (the `reactive_energy` device class; epic 3, decision 7h): check a new device class or unit against Home Assistant's sensor documentation before adding a catalogue row.
- **The password is never logged.** The broker is logged as `MqttConnectSettings.ToString()`, written by hand, and only as text. `MqttPublisherServiceTests.No_log_message_contains_the_password` guards it.
- TLS: `MqttCertificates.IsTrusted` decides (system store, or the private CA of `CaCertificatePath`; the host name is checked in both cases; only `AllowUntrustedCertificates` skips). `MqttSecurityCheck` warns once when a password would cross the network unencrypted.
- Tests: pure functions directly; the session and the service against `FakeMqttConnection` and a fake clock through `MqttHarness` (real board, real SDM120M type; `Answer(meter, values)` stores a reading as a poll loop would, `Identify` an identity; `BirthDelay` / `BirthDelays` fix the delay). `MqttSessionStateTests` and `MqttPublisherServiceTests` switch discovery off unless they are about it, so that they see availability and state alone; `MqttSessionDiscoveryTests` has it on. The discovery messages are golden tests (`MqttDiscoveryDocumentTests`). `MqttNetConnectionTests` runs the real library against `LoopbackMqttBroker`, a broker inside the test process (the `MQTTnet.Server` package, test project only): last will, retain and QoS, credentials, TLS trust. It is not a broker anyone has to install.

## Dashboard

The design is `docs/epics/2026-12-23-04-web-dashboard.md`, section 4. Data flow: **board → `DashboardFeed` (a flag) → `DashboardService` (tick) → snapshot → `SnapshotBroadcaster` → one queue per listener → `GET /events` → the page**. Everything up to the queue is in `PowerHub.Application/Dashboard/`; the endpoints and the page are in the host.

> **What the page shows comes from the snapshot, and the snapshot from the board.** A new quantity reaches the page by itself (through the catalogue). A new piece of status on the board (of a device, a line or an output) is added to `HubSnapshot`, `HubSnapshotBuilder`, `HubSnapshotJson` **and the page** in the same change, with the builder's and the JSON's tests; otherwise the hub knows something the page does not show. The page reads nothing but the snapshot.

- **The snapshot** (`HubSnapshot` and its records) is the whole hub at one moment: version, outputs, lines, devices, values. `HubSnapshotBuilder.Build` is pure: board + output statuses + version + now. Values are the type's quantities in catalogue order, rounded with the shared catalogue (the same number MQTT publishes; `HubSnapshotBuilderTests` compares the two documents), `null` for unknown; an unavailable device keeps its last values. `Primary` (five quantities, in the builder) marks what the page shows large; `Decimals` is what the value was rounded to, and what the page shows it with.
- **`HubSnapshotJson`** writes the JSON by hand: camelCase, durations in seconds, moments in UTC with milliseconds, non-finite numbers as `null`. **The snapshot is not a public interface**; it may change with any release.
- **`DashboardFeed`** is the board observer (it only sets a flag) and the `IDashboardFeed` the host serves from (`Latest`: built at that moment; `Subscribe`: a listener that gets the current snapshot at once). `Tick()` publishes one snapshot when something changed since the last one (the board, or an output's status, which is compared because outputs announce nothing) or when `KeepAliveInterval` (5 s) has passed. **With no listener nothing is built.** `DashboardService` calls `Tick` every `TickInterval` (250 ms): that cadence is the rate limit.
- **`SnapshotBroadcaster`**: a bounded queue (`QueueLength` 4, drop-oldest) per listener; publishing never waits. A slow browser gets fewer snapshots and loses nothing, because a snapshot is the whole state.
- **Switched off** (`DashboardOptions.Enabled=false`): the host does not call `AddDashboard()`, so there is no observer, no service and no `IDashboardFeed`. `DashboardOptions` is read in `PowerHubHost.Build` from the configuration, before the provider exists, because what is registered depends on it; its validator (`Port` 1 to 65535 when enabled) runs at start like the installation's.
- **The endpoints** (`PowerHub/Dashboard/DashboardEndpoints.cs`, host): `GET /` (the page), `GET /api/snapshot` (`IDashboardFeed.Latest`), `GET /events` (Server-Sent Events: `retry: 2000`, then one `data: <json>` frame per snapshot from the listener's own subscription). The only other address is `GET /health` (see "Health check"); nothing accepts a body. The stream also ends on `ApplicationStopping`, so an open page does not hold a shutdown up. A snapshot is one line of JSON, which is what makes it one `data:` line.
- **The page is embedded in the assembly** (`wwwroot/index.html` as the resource `PowerHub.wwwroot.index.html`, see the project file) and served from memory with a Content-Security-Policy that allows its own inline style and script and requests to the hub it came from, nothing else. No static-file middleware, no loose file: the page is there whatever the working directory is.
- **The page** (`PowerHub/wwwroot/index.html`) is one file with its style and script inside: no framework, no build step, nothing from another host. It opens one `EventSource("events")` (relative, so it also works under a path behind a proxy) and renders each snapshot. Rules it keeps, most of them pinned in `DashboardPageTests`: everything from the hub goes onto the page with `textContent` (never `innerHTML`); unknown is "—", never 0; every status has a word, not only a colour; an output gets a pill only when it is switched on (`enabled`), a normal one when connected and a greyed one (`pill idle`) with "connecting…" or "not configured" when not, so a switched-off output is not on the page at all; numbers are formatted in the browser's locale with the snapshot's `decimals`; the structure is built once per layout (`layoutOf`) and afterwards only texts change, so an opened list stays open; when the stream breaks, or stays silent for 12 s, the page marks everything stale and reconnects. The page knows no quantity and no meter type: it shows what the snapshot lists, `primary` ones large. **A test cannot see the page**: after changing it, look at it in a browser (both themes, a narrow window, a device that stopped answering, the hub stopped).
- Tests: `DashboardRig` (tests, `Fakes/`) is the feed on the real board with the real SDM120M type, a fake clock and a `FakeOutputStatus`; tests call `Feed.Tick()` themselves. `DashboardEndpointTests` goes through the hub's real wiring with the test server; `HubEndToEndTests` reads a meter's values back from `/api/snapshot`. `ReadmeDashboardTests` holds the README's `## Dashboard` section against the code (its options table and defaults against `DashboardOptions`, its "What is served" table against the mapped endpoints); it finds the tables by their headings, so rename a heading and the test together.

## Health check

`PowerHub.Application/Health/HubHeartbeat` holds the last sign of life of the hub's own loops. `PollingService` calls `Watch` per line it reads; `LinePoller` calls `Beat` every round and for every meter in it. A hub without lines is healthy. `GET /health` (`PowerHub/Health/HealthEndpoint`, mapped with the dashboard) answers 200, or 503 naming the stalled loop; the limit is 2 minutes or three times the loop's normal pause. The Dockerfile's `HEALTHCHECK` runs `dotnet PowerHub.dll --healthcheck` (`HealthProbe`): it reads the same configuration, asks `/health` on the dashboard port and starts nothing else; with the dashboard off it returns 0.

- **It is about the hub, not about its connections.** Beat on every pass, failed ones included. Never let an offline device or broker make it unhealthy: Traefik drops the route of an unhealthy container, and the dashboard with it.
- A new long-running loop that the hub cannot do without gets its own `Watch` and `Beat`.
- Tests: `HealthTests` (heartbeat, the real endpoint on a loopback port, the probe's exit codes).

## Configuration

- `PowerHubOptions` (`Lines[]` → `Devices[]`) is bound in `PowerHubHost` and checked by `PowerHubOptionsValidator`, which reports **every** problem, each naming its entry by position and name (`Lines[0] (line1).Devices[1] (meter2): …`). Disabled entries are checked too, except that a disabled line may have no host. `PowerHubHost.Build` runs the start-up validation itself (`IStartupValidator`), so an invalid installation throws `OptionsValidationException` from `Build`; `Program.cs` prints the failures one per line and exits with code 1. The message texts are pinned in `PowerHubOptionsValidatorTests`; a new option gets its rule and its test there, and a row in the README's table.
- `PowerHub/appsettings.json` is committed: every option with its default and no real value.
- `PowerHub/appsettings.development.json` holds a developer's own values; ignored by git (`.gitignore`) and by the image build (`.dockerignore`).
- Every option can be set from the environment with `__` as the section separator (`MqttOptions__Host`).
- The environment is selected with `DOTNET_ENVIRONMENT` (`development` in `launchSettings.json`, `Production` in the image).

## Version

`PowerHub.Application.HubVersion.Current` is the assembly's informational version without its `+<commit>` suffix. A local build is `0.0.0-dev` (`Directory.Build.props`); the image build passes the real one (`-p:Version=…`). It is logged at start.

## Docker

The root `Dockerfile` builds a multi-stage, framework-dependent image.

- The build stage runs on the build machine (`--platform=$BUILDPLATFORM`) and cross-compiles for the target (`-a $TARGETARCH`), so the two-platform build needs no emulation. **Keep `RUN` steps out of the runtime stage** for the same reason.
- Restore is its own layer: the project files are copied first. `ARG VERSION` (default `0.0.0-dev`) is declared after the restore so a new version keeps that layer.
- Runtime image `mcr.microsoft.com/dotnet/aspnet:10.0`, `DOTNET_ENVIRONMENT=Production`. The base image's `ASPNETCORE_HTTP_PORTS` is cleared: the hub decides itself whether and where it listens.
- `.dockerignore` keeps build output, tests, documentation and development settings out of the build context.

## Workflow

`.github/workflows/docker.yml` runs `dotnet test` (a failing test publishes nothing), then builds the image for `linux/amd64` and `linux/arm64` and pushes it to GHCR (`ghcr.io/thomasgodon/powerhub`) with the built-in `GITHUB_TOKEN`.

- **Push to `main`** touching a path that ends up in the image → `:unstable`. Changes to tests, documentation or the workflow alone build nothing.
- **`workflow_dispatch`** → `:unstable`.
- **Published GitHub release** → `:<version>` and `:latest`. `latest` only ever moves with a release.

**A release tag is named `v<version>`** (`v1.1.0`); only the first release, `1.0.0`, has none. The version passed to the build is the release tag without the leading `v` (the run fails for a tag that is not a version), or `0.0.0-unstable.g<short commit>`. The image tag has no `v`: `:1.1.0`.

**A new source project must be added in two places:** the `paths` list of the workflow and the restore layer of the `Dockerfile`. Otherwise its changes publish no image, or the restore layer misses it.
