# Epic 4: web dashboard

| | |
|---|---|
| Date | 2026-12-23 |
| Status | built |
| Needs | epic 2. Shows the MQTT status of epic 3 when that exists. |

## 1. Why

A hub without a face is hard to set up. Somebody who has just wired three meters to a gateway
wants to know, before thinking about brokers and home automation: does the hub reach the gateway,
does each meter answer, are the numbers plausible? The log answers that for a developer. A page
answers it for everybody, from a phone, standing at the distribution board.

After set-up the same page is the quickest answer to "is it the hub, the meter or the broker?".

## 2. Outcome and definition of done

- Opening the hub's address in a browser shows every configured line and device with its live
  values, updating by itself.
- A device that does not answer is visibly unavailable, with the reason the hub has.
- The page shows whether the hub reaches each gateway and the broker, and the hub's version.
- The page only reads. Nothing on it changes the hub or a meter.
- With the dashboard switched off the hub opens no port.
- The page works without any request to another host.

## 3. Scope

In scope: one page, one live stream, the options, the documentation.

Out of scope:

- Authentication. The page is read-only and meant for a trusted network; the README says so and
  shows how to switch it off or keep the port unpublished.
- History, charts over time, totals over meters. The page shows now.
- Changing configuration from the page.
- HTTPS termination. A reverse proxy does that where it is wanted.

## 4. Design

### 4.1 Options

Section `DashboardOptions`.

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | serve the dashboard. When `false` the hub listens on no port at all. |
| `Port` | `8080` | the port Kestrel binds, on all interfaces |

The hub binds the port explicitly from this option and logs it at start
(`Dashboard listening on http://*:8080`). The image's `EXPOSE` and a published port mapping
document the default; somebody who changes `Port` changes the mapping with it.

### 4.2 Endpoints

| Path | Answer |
|---|---|
| `GET /` | the page: one self-contained HTML file with its styles and script inside it |
| `GET /events` | Server-Sent Events: one `data: <json>` frame per snapshot |
| `GET /api/snapshot` | the latest snapshot as JSON, once |

- A client connecting to `/events` gets the latest snapshot at once, then every new one.
- `/api/snapshot` is for scripts and health checks, and for looking at what the page gets.
- There are no other endpoints, and none that accepts a body.

### 4.3 The snapshot

One JSON document describes the whole hub. Property names in camelCase.

```json
{
  "hubVersion": "1.0.0",
  "generatedAt": "2026-12-23T10:15:30Z",
  "outputs": [ { "name": "MQTT", "enabled": true, "active": true, "connected": true } ],
  "lines": [
    {
      "name": "line1",
      "endpoint": "gateway.example.lan:502",
      "connected": true,
      "pollInterval": 1.0,
      "lastRoundDuration": 0.4,
      "problem": null,
      "devices": [
        {
          "key": "meter1",
          "name": "Meter 1",
          "type": "SDM120M",
          "manufacturer": "Eastron",
          "model": "SDM120M",
          "unitId": 1,
          "available": true,
          "lastAnswered": "2026-12-23T10:15:29Z",
          "problem": null,
          "serialNumber": "<serial>",
          "firmware": "<version>",
          "values": [
            { "key": "voltage", "name": "Voltage", "unit": "V", "value": 230.2, "decimals": 1, "primary": true },
            { "key": "active_power", "name": "Power", "unit": "W", "value": 412, "decimals": 0, "primary": true }
          ]
        }
      ]
    }
  ]
}
```

- Built from the meter board of epic 2 and nothing else. The dashboard asks no meter anything.
- `values` holds the quantities the device's type offers, in catalogue order. An unknown value is
  `null`.
- Keys, names, units and rounding are the same as in the MQTT state document. The page and Home
  Assistant show the same number for the same thing.
- `primary` marks the handful of values shown large on a device's card; the rest are in its
  detail list.
- `decimals` is the number of decimals the value is rounded to. The page shows that many, so
  that 230.0 V does not become "230" and a column of numbers does not jump about.
- A snapshot is the whole state, not a change. A client that missed one has lost nothing.
- Durations are seconds as numbers; moments are UTC in ISO 8601.

The snapshot is for the hub's own page. It is **not** a public interface: its shape may change
with any release. Integrations use MQTT. The README says so next to `/api/snapshot`.

### 4.4 Broadcasting

- The dashboard is an observer of the meter board. On a change it builds a new snapshot and
  hands it to the broadcaster.
- The broadcaster keeps the latest snapshot and one small bounded queue per connected client.
  When a client is slower than the hub, its **oldest** queued snapshot is dropped: a slow browser
  gets fewer updates and never makes the hub wait or grow.
- Snapshots are built at most a few times per second (four). With many devices answering in
  quick succession the changes within that window share one snapshot.
- When nothing changes (every device unavailable) a snapshot is still sent every few seconds
  (five), so the page can tell "nothing new" from "connection lost".
- An output does not announce a change of its status; the dashboard compares it at every tick,
  so a broker that goes away shows within a quarter of a second, not with the next reading.
- While no client is connected nothing is built; `/api/snapshot` builds its answer when asked.
- With the dashboard disabled the observer is not registered and nothing is built.

### 4.5 The page

One file, `wwwroot/index.html`. No framework, no build step, no web font, no script or style from
another host: the page must work on a network without internet access.

Layout:

- **Header:** the name, the hub's version, one pill per output that is switched on (MQTT:
  *connected*, or greyed out with *not configured* / *connecting…*; an output that is switched
  off gets no pill), a light / dark switch, and an indicator for the live connection to the hub
  itself.
- **Per line:** a heading with the line's name and endpoint, a status (*connected*, or the
  problem), and the duration of the last round against the poll interval, flagged when the round
  does not fit.
- **Per device:** a card with its name, key, type and unit id; its availability; its primary
  values shown large; a detail list with every other value and its unit; serial number and
  firmware; when it last answered.
- **Nothing configured:** a short explanation with a pointer to the README's configuration
  section, instead of an empty page.

Behaviour:

- Unknown values show as "—". Never as 0.
- An unavailable device's card is dimmed, keeps its last values, and says since when it has not
  answered and why ("no answer", "connection refused", …).
- If the live stream breaks, the page says so prominently and marks everything as stale; the
  browser reconnects by itself. A page that keeps showing old numbers as if they were live is
  worse than no page.
- Numbers are formatted in the browser's locale; units are always shown.
- The light / dark choice follows the system setting until the user picks one, and is remembered
  in the browser.
- Usable at phone width: cards stack in one column.
- Text has sufficient contrast in both themes; status is never conveyed by colour alone (each
  state has a word).
- All text from the hub is inserted as text, never as markup: device names come from a
  configuration file a user wrote.
- The page's structure is built once per layout (the set of lines, devices and values) and
  after that only its texts are changed: an opened detail list stays open and a selection stays
  selected while values arrive several times a second.
- Besides the stream's own error event the page watches for silence: the hub sends a snapshot
  at least every five seconds, so twelve seconds without one means the connection is dead even
  if the browser has not noticed (a proxy that buffers, a phone back from sleep). It then marks
  everything as stale and connects again.

### 4.6 Hosting

- The host is already a web application (epic 1), with a server that listens on nothing
  (`NoListeningServer`). This epic makes it listen: when `DashboardOptions.Enabled`, Kestrel on
  `DashboardOptions.Port`; when disabled, the no-listening server stays.
- The options are read before the host is built, because whether to bind a port is decided then.
- The page and the stream are served by the same process as the polling. Serving a client never
  runs on a poll loop's thread.
- The page is embedded in the hub's assembly and served from memory, not read from a `wwwroot`
  folder at run time: it is there whatever the working directory is. Its response carries a
  Content-Security-Policy that lets the browser itself refuse any request to another host.
- An open event stream ends when the hub stops, so a browser tab does not hold a shutdown up.

## 5. Stories

### Story 1: the snapshot and the broadcaster

**Goal.** The state of the hub as one document, delivered to any number of listeners without
their being able to slow the hub down.

**What changes** (application layer):

- `DashboardOptions`.
- The snapshot types and the function that builds a snapshot from the board, the output statuses
  and the hub version. Value keys, names, units and rounding come from the shared catalogue:
  move the catalogue's output-neutral part (key, name, unit, rounding) from the MQTT folder to
  the application layer in this story, so both outputs use one list. The columns only MQTT needs
  (device class, state class, enabled by default) stay where they are.
- The broadcaster of 4.4 and the board observer that feeds it, with the rate limit and the
  keep-alive snapshot.
- `appsettings.json`: the `DashboardOptions` section.

**Acceptance.**

- A snapshot contains every enabled line and device from configuration before any meter has
  answered, with the devices unavailable and their values `null`.
- A reading changes the device's values in the next snapshot.
- A listener that never reads does not block the board, a poll or another listener.
- A new listener gets the latest snapshot immediately.

**Tests.** The builder: empty hub; device never reached; device with a full reading; unknown
values; an unavailable device keeping its last values; a line that is down; output statuses in
each state. The same value has the same key, unit and rounding as in the MQTT state document
(compare both builders over one reading). The broadcaster: fan-out to several listeners, latest
on subscribe, drop-oldest when a listener is full, removal when a listener goes away, the rate
limit and the keep-alive with a fake clock.

### Story 2: endpoints and hosting

**Goal.** The snapshot reaches a browser.

**What changes** (host):

- Kestrel bound as in 4.6; the start-up log line.
- The three endpoints of 4.2; static file serving for the page.
- `Dockerfile`: `EXPOSE 8080`. `compose.example.yaml`: the port mapping.

**Acceptance.**

- `GET /api/snapshot` returns the document of 4.3.
- `GET /events` returns `text/event-stream`, sends the latest snapshot at once and further ones
  as devices change; closing the browser tab releases its listener.
- With `DashboardOptions__Enabled=false` the hub logs no listening address and the port is
  closed.
- With `DashboardOptions__Port=9000` the hub listens on 9000.
- Stopping the hub while a browser is connected ends within a few seconds.

**Tests.** Through the test host: status and content type of each endpoint; the first event
frame; a second frame after a change on the board; no listener left after the client disconnects;
the disabled case registers no endpoints.

### Story 3: the page

**Goal.** The page of 4.5.

**What changes.** `PowerHub/wwwroot/index.html`.

**Acceptance.**

- With two lines and several devices, some unavailable, the page shows each as described in 4.5
  and updates without reloading.
- Stopping the hub: the page reports the lost connection within a few seconds and marks its
  content as stale; starting the hub again brings it back without a reload.
- No lines configured: the explanation is shown.
- The page makes no request to any host but the hub (check the browser's network view).
- At 360 pixels width nothing is cut off or overlaps, in both themes.
- A device named `<b>x</b>` is shown literally.

**Tests.** A test that the served page contains no `http://` or `https://` reference to another
host. The behaviour is checked by hand against a hub connected to a Modbus TCP simulator on the
developer's machine (as in epic 2, story 4), in a desktop and a phone-sized window, in both
themes.

**As built.** `DashboardPageTests` holds what can be said without a browser: no reference to
another host, nothing loaded but the page itself, one `EventSource` on a relative address, no
way of inserting markup, a word for every status. The check by hand was done in Chrome against
the hub's image and a scripted stand-in for a gateway (two lines; meters that answer, one that
stops answering, one that never answers, a line whose host does not exist): live updates, both
themes and the remembered choice, a device name with markup in it shown literally, the
unavailable card with its last values, the stale marking when the hub stops and the recovery
when it starts again, the explanation without lines, a round that does not fit. The 360 pixel
width was checked by narrowing the page inside a desktop window, not on a phone.

### Story 4: documentation

**Goal.** A user knows the page exists, what it shows, and how to keep it private.

**What changes.**

- `README.md`, section "Dashboard": what it shows, the options, the port mapping, that it is
  read-only and unauthenticated and therefore for a trusted network, how to switch it off, that
  `/api/snapshot` is not a stable interface.
- `CLAUDE.md`: the data flow from board to page, and the maintenance rule: a new quantity or a
  new piece of device status is added to the snapshot and the page in the same change as to the
  board.

**Acceptance.** The README's port and option names match the code's defaults.

**Tests.** None beyond the default-configuration test of epic 1, which now also pins the
dashboard's defaults.

**As built.** The README has a section of its own, "Dashboard", next to the one for MQTT; the
configuration chapter points to it. `ReadmeDashboardTests` holds it against the code: the options
table and its defaults against `DashboardOptions`, the table of addresses against the endpoints
the hub maps.

## 6. Decisions

**6a. Server-Sent Events, not WebSockets or polling.** The data flows one way. SSE is plain HTTP,
passes through proxies, reconnects by itself in every browser, and needs no library on either
side.

**6b. Whole snapshots, not changes.** A few kilobytes per update for a home-sized installation.
In return there is no ordering, no missed-update and no resynchronisation problem, and dropping a
snapshot for a slow client is harmless.

**6c. One self-contained file.** No build chain to maintain for a single page, nothing to fetch
from elsewhere, and the page is as available as the hub.

**6d. No authentication.** The page changes nothing and shows meter values. Adding logins to a
hub means storing secrets and getting security details right for little gain; a user who needs
protection puts the port behind what they already use for that, or switches the page off.

**6e. The dashboard reads the board, not the meters and not MQTT.** It shows what the hub knows,
which is the point of it during set-up, and it works with MQTT switched off.

**6f. The snapshot is not a public interface.** One documented interface (MQTT) is enough to
keep stable. Keeping the page's document free to change is what lets the page improve.

## 7. Risks

| Risk | Consequence | Mitigation |
|---|---|---|
| The port is published to an untrusted network | meter values and gateway host names are readable by others | stated in the README; easy to switch off; nothing can be changed through it |
| Many devices, fast lines | frequent large snapshots | the rate limit of 4.4; whole snapshots stay small at any realistic size |
| A browser tab left open for weeks | a listener held for ever | one bounded queue per client; listeners are released on disconnect |
| The page and MQTT disagree about a value | confusion during set-up | one catalogue for both, and a test that compares them |
| A status is shown that the hub does not really know | misplaced trust in the page | the page shows the stream's own state and ages everything when it breaks |
