# Tools

Helper scripts for this repository. More tools will be added here.

Each tool is a pair of files: a `.ps1` wrapper that you run, and a `.sh` script that runs inside a
container. They need Docker. Run them in PowerShell from the repo root.

## gen-certs

Creates the private CA, the broker certificate, the backend certificate and the device
certificates in `certs\`. It never overwrites an existing certificate or key.

```powershell
.\tools\gen-certs.ps1
```

Files, options and what must stay secret: [local infrastructure](../infra/compose/README.md#certificates).

## test-broker-acl

Checks that the running broker requires client certificates and enforces its access rules.
Start the stack first.

```powershell
.\tools\test-broker-acl.ps1
```

What it proves and its exit codes: [local infrastructure](../infra/compose/README.md#testing).

## new-module

Creates the five projects of a backend module (Contracts, Domain, Application, Infrastructure, Api),
adds them to `Laundry.slnx` and wires the module into the Host. Runs in Windows PowerShell 5.1, needs
only the .NET SDK. It stops if the module folder already exists and never overwrites anything.

```powershell
.\tools\new-module.ps1 -Name Identity
```
