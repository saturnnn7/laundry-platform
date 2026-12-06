#!/bin/sh
# Checks the license of every NuGet package of the backend solution.
# Arguments are passed to the program as they are, for example: bash tools/check-licenses.sh --self-test
# Exit codes: 0 all pass, 1 a package fails, 2 the tool could not do its job.
set -u

if ! command -v dotnet >/dev/null 2>&1; then
  echo "dotnet was not found. Install the .NET 10 SDK." >&2
  exit 2
fi

cd "$(dirname "$0")/.." || exit 2
exec dotnet run tools/check-licenses.cs -- "$@"
