# Epic 1: foundation and delivery

| | |
|---|---|
| Date | 2026-12-23 |
| Status | built; story 3 verified by the first push to `main` (`:unstable`) and by release 1.0.0 (`:latest`, reporting `1.0.0`) |
| Needs | nothing |

## 1. Why

Everything else needs a place to live and a way to reach a user. The hub is meant to run
unattended on a small machine next to the meters, so "delivered" means a container image somebody
can pull, for the two processor families such machines have, built by a pipeline that does not
publish code whose tests fail.

Doing this first also means every later story is tested and shipped the same way from its first
commit, instead of the pipeline being fitted around finished code.

## 2. Outcome and definition of done

- `dotnet build` and `dotnet test` pass from a fresh clone, with no configuration.
- `dotnet run --project PowerHub` starts a host that does nothing yet, logs its version and stops
  cleanly on Ctrl+C.
- `docker build .` produces an image that starts the same way.
- A push to `main` that changes the image's content publishes `ghcr.io/<owner>/powerhub:unstable`
  for `linux/amd64` and `linux/arm64`. A published GitHub release publishes `:<version>` and
  `:latest`.
- The hub knows its own version, and that version is the release tag.
- `README.md` tells a user how to run the image; `CLAUDE.md` tells a contributor how the solution
  is built and what its rules are.

## 3. Scope

In scope: the solution and its projects, version stamping, the Dockerfile, the workflow, the two
documents, a compose example.

Out of scope: any behaviour. No Modbus, no MQTT, no dashboard. A registry other than GHCR. Signing
or attesting images.

The repository is under the MIT licence; `LICENSE` is already in the root.

## 4. Design

### 4.1 Solution layout

Four projects and a test project, dependencies pointing one way:

```
PowerHub.Domain  ◄──  PowerHub.Application  ◄──  PowerHub.Infrastructure  ◄──  PowerHub (host)
                                                                                    ▲
                                                             PowerHub.Tests ────────┘ (references all)
```

| Project | Holds | May reference |
|---|---|---|
| `PowerHub.Domain` | what a meter and a reading are | nothing |
| `PowerHub.Application` | polling, the state of every meter, the ports the adapters implement | Domain |
| `PowerHub.Infrastructure` | Modbus, the meter drivers, MQTT | Domain, Application, the libraries |
| `PowerHub` | the host: `Program.cs`, configuration files, the dashboard's endpoints and page | all |
| `PowerHub.Tests` | xUnit tests, hand-written fakes | all |

- Target framework `net10.0`, nullable reference types and implicit usings on, in every project.
- The solution file is `PowerHub.slnx`.
- The host uses `Microsoft.NET.Sdk.Web` from the start: the dashboard of epic 4 needs Kestrel, and
  changing the SDK later changes the runtime image. Until epic 4 it binds no port.
- Each of Application and Infrastructure exposes one registration method (`AddApplication()`,
  `AddInfrastructure(configuration)`); `Program.cs` calls both and nothing else knows how a layer
  is wired.
- Types are `internal` unless something outside the assembly needs them; the test project sees
  internals through `InternalsVisibleTo`.
- No mocking library and no mediator library. Tests use small hand-written fakes; the few places
  where one part of the hub tells several others something use a plain interface and a loop.

### 4.2 Version

- `Directory.Build.props` sets `Version` to `0.0.0-dev` when the build did not pass one.
- `PowerHub.Application.HubVersion.Current` is the assembly's informational version without its
  `+<commit>` suffix. It is logged at start; later epics show it on the dashboard and report it to
  Home Assistant.
- The image build passes the version in (`-p:Version=…`):

| Build | Version |
|---|---|
| GitHub release `1.2.3` or `v1.2.3` | `1.2.3` |
| push to `main`, manual run | `0.0.0-unstable.g<short commit>` |
| local | `0.0.0-dev` |

### 4.3 Image

- Multi-stage `Dockerfile` in the repository root. The build stage runs on the build machine's own
  platform (`--platform=$BUILDPLATFORM`) and cross-compiles for the target (`-a $TARGETARCH`), so
  a two-platform build needs no emulation. For the same reason the runtime stage contains no `RUN`
  step.
- Restore is its own layer: project files are copied first, then `dotnet restore`, then the rest.
  `ARG VERSION` is declared after the restore so a new version does not discard that layer.
- Framework-dependent publish on `mcr.microsoft.com/dotnet/aspnet:10.0`.
- `DOTNET_ENVIRONMENT=Production`. The base image's `ASPNETCORE_HTTP_PORTS` is cleared, because
  the hub binds its port itself (epic 4) and the default would only produce a misleading warning.
- `.dockerignore` keeps build output, tests, documentation and `appsettings.development.json` out
  of the build context. Nothing local reaches the image.

### 4.4 Workflow

One workflow, `.github/workflows/docker.yml`.

| Trigger | Tags |
|---|---|
| push to `main` that changes a path that ends up in the image | `unstable` |
| manual run (`workflow_dispatch`) | `unstable` |
| published GitHub release | `<version>` and `latest` |

- The path filter lists the four source projects, `PowerHub.slnx`, `Directory.Build.props`,
  `Dockerfile` and `.dockerignore`. A change to tests, documentation or the workflow alone builds
  nothing.
- Steps: check out, set up .NET 10, `dotnet test`, determine the version, set up Buildx, log in to
  GHCR with the built-in `GITHUB_TOKEN`, compute tags and labels, build and push both platforms
  with the GitHub Actions layer cache.
- The image's labels (source repository, revision, version, licence) are derived from the
  repository by the metadata step; the licence label follows from `LICENSE`.
- A failing test publishes nothing.
- A release tag that is not a version (`1.2.3`, `v1.2.3`, optionally with a pre-release suffix)
  fails the run with a message that says how to name it.
- `latest` only ever moves with a release.
- A newer push to `main` cancels an unstable build that is still running; a release build is never
  cancelled.
- Permissions: `contents: read`, `packages: write`. No secrets beyond the built-in token.

### 4.5 Configuration files

- `PowerHub/appsettings.json` is committed and holds every option with its default and **no** real
  value: no lines, an empty broker host.
- `PowerHub/appsettings.development.json` is for a developer's own values and is ignored by git
  and by the image build.
- Every option can be set from the environment with `__` as the separator
  (`MqttOptions__Host=mqtt.example.com`).

## 5. Stories

### Story 1: solution skeleton

**Goal.** A solution that builds, tests and runs, with the layering in place and nothing in it.

**What changes.**

- `PowerHub.slnx`, the five projects of 4.1 with their references, `Directory.Build.props`.
- `PowerHub.Application/HubVersion.cs`.
- `AddApplication()` and `AddInfrastructure(configuration)`, empty for now.
- `PowerHub/PowerHubHost.cs`: the composition root. Takes a builder, calls both registration
  methods, switches on service-provider validation, logs `PowerHub <version> starting`.
  `Program.cs` only creates the builder, calls it and runs; the tests call it with a builder of
  their own, so the wiring that is tested is the wiring that starts.
- `PowerHub/NoListeningServer.cs`: a web server that listens on nothing, registered in place of
  Kestrel while there is no page to serve. Leaving Kestrel without an address is not enough: it
  then binds its default port.
- `PowerHub/appsettings.json` with the `Logging` section only;
  `PowerHub/Properties/launchSettings.json` selecting the development environment.
- `.gitignore`: add `appsettings.development.json` if the existing file does not cover it.

**Acceptance.**

- `dotnet build PowerHub.slnx` gives no warnings.
- `dotnet run --project PowerHub` logs the version `0.0.0-dev` and exits with code 0 on Ctrl+C.
- A project reference against the direction of 4.1 does not exist.

**Tests.**

- `HubVersion.Current` has no `+` suffix and is not empty.
- The host's service provider builds from the committed `appsettings.json` and from no
  configuration at all (`ValidateOnBuild`), so a registration mistake fails a test instead of a
  container. This test stays for the life of the project; later stories extend it.
- A test that fails when a lower layer references a higher one (compare the referenced assembly
  names of each project's assembly).
- The started hub has no listening server.

### Story 2: container image

**Goal.** The hub as an image for both platforms.

**What changes.** `Dockerfile`, `.dockerignore`, and `compose.example.yaml` with the image, a
restart policy and commented placeholders for the settings later epics add.

**Acceptance.**

- `docker build -t powerhub:test .` succeeds, and so does `--platform linux/arm64`.
- `docker run --rm powerhub:test` logs version `0.0.0-dev`;
  `docker build --build-arg VERSION=9.9.9 …` logs `9.9.9`.
- The image contains no `appsettings.development.json` and no test assembly.
- `docker stop` ends the container within the default grace period, without a kill.

**Tests.** None automated; the acceptance points are run by hand once and then by every workflow
run.

### Story 3: publish to the GitHub container registry

**Goal.** Every relevant change on `main`, and every release, becomes an image without anybody
doing anything.

**What changes.** `.github/workflows/docker.yml` as in 4.4.

**Acceptance.**

- A push that changes only `README.md` starts no run.
- A push that changes a source file publishes `:unstable` for `linux/amd64` and `linux/arm64`,
  reporting `0.0.0-unstable.g<commit>`.
- A release named `1.0.0` publishes `:1.0.0` and `:latest`, reporting `1.0.0`. A release named
  `first` fails with a clear message and publishes nothing.
- With a deliberately failing test the run fails before the build step.

**Tests.** The workflow is its own test. Check the four acceptance points once, the last one on a
branch with the trigger temporarily widened, and remove that change before merging.

**Note.** The first image is private until the package's visibility is changed in the repository's
package settings. That is a setting, not something the workflow can do; the README's pull
instructions assume it is public.

### Story 4: project documents

**Goal.** A user can run the hub; a contributor knows the rules.

**What changes.**

- `README.md`: what PowerHub is in two sentences, supported meters (a table that later epics
  fill), how to run it (`docker run`, the compose example), how configuration works (the file,
  the environment, `__`), image tags and what each means, how to build from source, the licence
  (MIT, linking to `LICENSE`).
- `CLAUDE.md`: the commands, the layout and dependency rule of 4.1, how configuration and versions
  work, the Docker and workflow behaviour of 4.3 and 4.4, and the standing rules: the public
  repository rule, "no test needs hardware", "registers come from the skill", and "update the
  documents in the same change".

**Acceptance.**

- Following the README on a machine with only Docker gets a running container.
- Neither document contains a real host name, address or credential.

**Tests.** None.

## 6. Decisions

**6a. Four projects for a small program.** The layering costs a few project files. It buys the
one property the hub depends on: meter knowledge, transport and outputs cannot reach into each
other, so a meter type or an output is added without touching the rest, and each can be tested
without the others.

**6b. Web SDK before there is a web page.** See 4.1. The cost is a slightly larger base image from
the first release.

**6c. No mediator library.** The hub has one event that several parts care about ("this meter has
a new state"). An interface and a loop with a try/catch per receiver does that in a dozen lines,
with one dependency fewer and a call stack that can be read.

**6d. `unstable` instead of `latest` for `main`.** Somebody who runs `:latest` unattended gets
what was released on purpose. `:unstable` is for trying a change before it is released.

**6e. Tests gate the image, in the same workflow.** A separate test workflow would let an image be
published while its tests are still running, or after they failed.

## 7. Risks

| Risk | Consequence | Mitigation |
|---|---|---|
| A new source project is added but not to the workflow's path filter or the Dockerfile's restore layer | its changes publish no image, or the restore layer misses it | both lists are named in `CLAUDE.md` as things a new project must be added to |
| The package stays private after the first publish | users cannot pull | story 3's note; the README says where the setting is |
| Cross-compiling hides a platform-specific fault | an image that builds but fails on one platform | the hub has no native dependencies; the first release is started once on each platform |
