# Xtate.Core

[![NuGet](https://img.shields.io/nuget/v/Xtate.Core.svg)](https://www.nuget.org/packages/Xtate.Core)
[![CodeQL](https://github.com/TSSArt/Xtate.Core/actions/workflows/codeql.yml/badge.svg)](https://github.com/TSSArt/Xtate.Core/actions/workflows/codeql.yml)
[![License: AGPL-3.0-or-later](https://img.shields.io/badge/license-AGPL--3.0--or--later-blue.svg)](LICENSE)

Xtate.Core is the core .NET state-machine library for [Xtate](https://xtate.net/). It implements the [W3C SCXML specification](https://www.w3.org/TR/scxml/) and provides the model, parser, interpreter, hosting, transport, and persistence infrastructure used by the Xtate ecosystem.

## Features

- Parse and serialize SCXML documents, including optional XInclude support.
- Build state machines through object-model and fluent C# APIs.
- Execute state machines with an asynchronous SCXML interpreter.
- Select pluggable null, runtime, XPath, or external data-model handlers.
- Route events through in-process, HTTP, and named-pipe I/O processors.
- Invoke external services and optionally persist interpreter state.
- Compose features explicitly through [Xtate.IoC](https://www.nuget.org/packages/Xtate.IoC/).

## Installation

Install the package from [NuGet](https://www.nuget.org/packages/Xtate.Core):

```shell
dotnet add package Xtate.Core
```

## Quick start

The following example runs a minimal SCXML document and reads its final data:

```csharp
using Xtate.Class;
using Xtate.Interpreter;
using Xtate.Interpreter.DependencyInjection;
using Xtate.IoC;

const string scxml = """
    <scxml xmlns="http://www.w3.org/2005/07/scxml"
           version="1.0"
           datamodel="xpath"
           initial="done">
      <final id="done">
        <donedata>
          <content>Hello from Xtate!</content>
        </donedata>
      </final>
    </scxml>
    """;

var services = new ServiceCollection();
var stateMachine = new ScxmlStringStateMachine(scxml);

stateMachine.AddServices(services);
services.AddModule<StateMachineInterpreterModule>();

var provider = services.BuildProvider();
var interpreter = await provider.GetRequiredService<IStateMachineInterpreter>();
var result = await interpreter.Run();

Console.WriteLine(result);
```

A program that runs state machines uses the application, which starts and stops the host:

```csharp
await using var application = await XtateApplication.CreateBuilder().Start();

var result = await application.ExecuteStateMachine(scxml);
```

The data models `null`, `runtime` and `xpath` are there. ECMAScript is added with the package `Xtate.DataModel.EcmaScript`
and `AddModule<EcmaScriptDataModelHandlerModule>()`.

Features are registered through module classes such as `StateMachineInterpreterModule`, `ScxmlModule`, and `PersistenceModule`.

Delayed SCXML sends use the host's `TimeProvider`, with `TimeProvider.System` as the default. A host can register a
different provider in its service collection. The persistent scheduler stores a UTC delivery deadline and uses the same
provider to determine how much time is left when a machine resumes.

## Options of one state machine

`XtateApplicationOptions` holds for every state machine. A state machine can be started with options of its own:

```csharp
await application.StartStateMachine(uri, configureOptions: options =>
{
	options.PersistenceLevel = PersistenceLevel.Event;
	options.SuspendOnIdleTimeout = TimeSpan.FromMinutes(1);
});
```

- `PersistenceLevel` holds for the machines it invokes too. `None` turns persistence off: nothing is written, and a suspend of
  the application destroys the machine, so its `onexit` handlers run. When persistence is off for the application, a machine cannot turn
  it on: the setting has no effect, and the log tells it (14908).
- `SuspendOnIdleTimeout` holds for the machine and everything it invokes, which sleep as a whole. It has an effect only when the
  application has a `SuspendOnIdleTimeout` of its own. When the application is persisted without one, the log tells it (15410).
- The other options hold for this machine alone. A resumed machine gets its own options back.
- A machine that allows itself XInclude or ignores unhandled errors, while the application does not, is told in the log at each start
  and resume (14909, 14910).
- A machine started by `<start>` is on its own and has the options of the application.

## Supported frameworks

The library targets .NET 11, .NET 10, .NET 9, .NET 8, .NET Standard 2.0, and .NET Framework 4.6.2.

## Building from source

Install a .NET SDK capable of building the repository's target frameworks. Mono is required when building or testing the .NET Framework target on a non-Windows system.

```shell
git clone https://github.com/TSSArt/Xtate.Core.git
cd Xtate.Core
dotnet restore
dotnet build Xtate.Core.sln
dotnet test Xtate.Core.sln
```

For a faster focused test loop:

```shell
dotnet test test/Xtate.Core.Test/Xtate.Core.Test.csproj \
  --framework net10.0 \
  --filter "FullyQualifiedName~InterpreterTest"
```

## Repository layout

| Path | Description |
| --- | --- |
| `src/Xtate.Core` | Library source and NuGet package project |
| `test/Xtate.Core.Test` | MSTest unit, integration, persistence, and SCXML behavior tests |
| `.github/instructions` | Path-specific guidance for coding agents |
| `.github/workflows` | Build, security analysis, and publishing workflows |
| `.agents` | Repository guide and focused test-planning documents |

## Event ids

The log records of this project use the event ids 10000–19999. An id belongs to one record and is used nowhere else in the solution. Each class takes the next free hundred of its component. Ids below 10000 are free for applications that use the engine.

| Ids | Component |
| --- | --- |
| 10000–10999 | Common (`TaskMonitor`, `IoBoundTaskScheduler`) |
| 11000–11999 | Interpreter; 11301 is every `<log>` of a state machine |
| 12000–12999 | Data model |
| 13000–13999 | IO processors |
| 14000–14999 | State machine host; 14800 `XtateApplicationBuilder` |
| 15000–15999 | Persistence: 15000 `LocalStateMachineDirectory`, 15100 `LocalSuspendedEventScheduler`, 15200 storage (`FileStorageProvider` 15201, `StreamStorage` 15211–15213), 15221 `PersistedEventQueue`, 15252 `StateMachinePersistingInterpreter`, 15300 `PersistedInterpreterModelGetter`, 15400 `PersistedStateMachineScopeManager`, 15500 `PersistedStateMachineScopeManagerBase`, 15600 `OnDemandStateMachineScopeManager`, 15621 `OnDemandStateMachineDispatcher`, 15652 `OnDemandStateMachineHost`, 15700 `StateMachineTree`, 15800 event schedulers (`PersistedEventScheduler` 15801, `OnDemandEventScheduler` 15811), 15900 invokes (`PersistedExternalServiceScopeManager` 15901, `PersistedExternalServiceController` 15911, `PersistedStateMachineExternalService` 15921, `PersistedStateMachineController` 15931) |
| 16000–16999 | Resource loaders; from 16500 the SCXML reader |
| 17000–17999 | External services |
| 18000–18999 | Actions |
| 19000–19999 | Security |

## Contributing

Contributions are welcome. Read the [repository guide](.agents/AGENTS.md), follow `.editorconfig`, and add or update tests for behavioral changes. Keep generated files and unrelated work unchanged.

Use [GitHub Issues](https://github.com/TSSArt/Xtate.Core/issues) for bug reports and feature requests. For bugs, include the target framework, a minimal SCXML document or code sample, and the expected and actual behavior.

## License

Xtate.Core is licensed under the [GNU Affero General Public License v3.0 or later](LICENSE).
