# Epics

PowerHub is specified as epics, each a Markdown file with its stories. An epic states what the
hub must do and why; a story is one change that can be built, tested and merged on its own.

| # | Epic | Delivers |
|---|---|---|
| 1 | [Foundation and delivery](2026-12-23-01-foundation-and-delivery.md) | a solution that builds, tests, and is published as a container image |
| 2 | [Modbus lines and meters](2026-12-23-02-modbus-lines-and-meters.md) | configured lines and meters, polled; the Eastron SDM120M |
| 3 | [MQTT output with Home Assistant discovery](2026-12-23-03-mqtt-home-assistant.md) | every meter as a device in Home Assistant |
| 4 | [Web dashboard](2026-12-23-04-web-dashboard.md) | a read-only page with every meter's live values and status |

## Build order

Epics in the order above, stories in the order they are numbered. Epic 2 needs epic 1. Epics 3 and
4 each need epic 2 and not each other; the dashboard's MQTT status (epic 4, story 1) is the only
place they meet.

Version 1.0.0 is everything in these four epics. It is released by publishing a GitHub release
named `1.0.0`; the workflow of epic 1 does the rest.

## Rules for every story

- **Done** means `dotnet build` and `dotnet test` pass, and the documentation that the change
  touches (`README.md`, `CLAUDE.md`, the meter skill) is updated in the same change.
- **No test needs hardware.** Not a meter, not a gateway, not a broker. Meters are tested from raw
  register blocks, MQTT against a fake connection, time through a fake clock.
- **This repository is public.** Documentation, examples, tests and comments describe the product
  for any user. No real host names, addresses, serial numbers, credentials or site layouts: use
  `gateway.example.lan`, `mqtt.example.com` and made-up meter keys such as `meter1`.
- **Register addresses come from the vendor's document**, through the `power-meter-modbus` skill
  (in `thomasgodon/claude-skills`, `plugins/power-meter-modbus/`; it started in this repository).
  A register in code that is not in the skill's reference file is a defect in one of the two.
- **Topics, JSON keys, option names and unique ids are a public interface** from the first
  release on. Adding one is not breaking; renaming or removing one needs a major version.

## Licence

PowerHub is released under the MIT licence (`LICENSE` in the repository root). The README names
it, and the image carries it as a label.
