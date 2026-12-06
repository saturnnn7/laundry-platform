# Tools

Helper scripts for this repository. More tools will be added here.

Most tools are a pair of files: a `.ps1` wrapper that you run, and a `.sh` script that runs inside a
container. They need Docker. Run them in PowerShell from the repo root. Three tools differ: `new-module` is a
`.ps1` only and needs only the .NET SDK; `check-licenses` needs only the .NET SDK and no Docker, and its `.sh` is a
wrapper that runs on Linux too; `demo` is a `.ps1` only and needs Docker, the .NET SDK and uv.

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

## demo

Runs the whole demo: broker and database, the Host, a demo account, the simulator, and checks of a clean stop, a
killed simulator and an unknown device. It asks you to press Ctrl+C in the simulator window and in the Host window.
It needs the .NET SDK, Docker, uv, the certificates and the Host secrets, and it stops what it started.

```powershell
.\tools\demo.ps1
.\tools\demo.ps1 -CheckOnly
```

The steps and the prerequisites: [demo script](../src/backend/README.md#demo-script).

## check-licenses

Checks the license of every NuGet package of the backend solution, transitive packages included (04, section 6:
permissive licenses only). It lists the packages with `dotnet list package --include-transitive`, reads the
`.nuspec` of each one from the NuGet global packages folder and judges the SPDX expression in its
`<license type="expression">` element. The logic is one C# file, `tools/check-licenses.cs`, run by the .NET 10
SDK; it uses no package. This tool does not need Docker. It restores the solution first if the assets files are
missing, and it changes no tracked file.
The CI job `backend` runs it after the build.

```powershell
.\tools\check-licenses.ps1
.\tools\check-licenses.ps1 --self-test
```

```bash
bash tools/check-licenses.sh
bash tools/check-licenses.sh --self-test
```

Both wrappers run from the repo root and pass their arguments on. `--self-test` checks the expression
evaluator and the nuspec reader on built-in samples and needs no restore and no network. `--solution PATH`
checks another solution file.

Exit codes: 0 every package passes, 1 at least one package fails, 2 the tool could not do its job (no `dotnet`,
restore failed, nuspec not found, bad data file).

The output is the number of packages, a table of license -> count, and one line per failing package with its id,
version, the license found and the reason.

**Allowlist** (`tools/licenses-allowed.txt`, one SPDX id per line, `#` starts a comment, case does not matter).
"Permissive" here means: you may use, change and ship the code in a closed or open product, and the only duties
are to keep the copyright notice and the license text.

| License | Meaning |
|---|---|
| MIT | Keep the notice. Nothing else. |
| Apache-2.0 | Keep the notice, state changes; includes a patent grant. |
| BSD-2-Clause | Keep the notice. |
| BSD-3-Clause | Keep the notice; do not use the authors' names to promote the product. |
| ISC | Same effect as MIT, shorter text. |
| PostgreSQL | Same effect as MIT, the license of PostgreSQL and Npgsql. |

An expression passes like this: a single id must be on the allowlist; `A OR B` passes when one side passes;
`A AND B` passes when both sides pass; parentheses are supported; a `WITH` clause never passes.

**Exceptions** (`tools/licenses-exceptions.txt`): one line per exception and per version,
`PackageId | Version | reason`. All three fields are required, a line missing the version or the reason is an
error (exit 2). The id is compared without regard to case, the version must match exactly the version the tool
prints. A new version of the package therefore fails again, so its license is looked at again. A package that passes
by exception is printed as `EXCEPTION <id> <version>: <reason>` and counted in the row `allowed by exception`. An
exception that matches no package is printed as `unused exception`; it is a note, not a failure.

**No license metadata**: a package with no `license` element, with a `license` of type `file`, or with only a
`licenseUrl` has no license expression. It fails unless it is in the exceptions file.

Changing the allowlist or the exceptions file is a decision. Write the reason down (in the decision log, and in the
reason column of an exception) before the change is made; never change them only to make a run pass.
