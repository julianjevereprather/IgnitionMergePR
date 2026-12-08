#!/bin/bash
set -euo pipefail
cd "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
if ! command -v dotnet >/dev/null 2>&1; then
    echo "The .NET SDK is required. Install it, reopen Terminal, and run this script again." >&2
    exit 1
fi
dotnet build Launcher.csproj -c Release --nologo -p:EnableWindowsTargeting=true
if [[ "${1:-}" == "--tests" ]]; then
    dotnet build tests/PrMerge.Regression.csproj -c Release --nologo
    echo "Run tests/bin/Release/net48/PrMerge.Regression.exe in your existing Whisky bottle."
    echo "It writes test-results.txt beside that executable."
fi
echo "Built: $(pwd)/bin/Release/net48/Ignition.exe"
echo "Run this executable through your existing Whisky bottle."
