#!/usr/bin/env bash
# Baut Mods, App und führt die Tests aus. Unter Windows in Git Bash, sonst in jeder Shell.
#   tools/build.sh            bauen und testen
#   tools/build.sh publish    zusätzlich fertige Programme für Windows und Linux nach artifacts/
set -euo pipefail
cd "$(dirname "$0")/.."

# Fika steht unter CC BY-NC-SA und liegt deshalb nicht im Repo
fika=3.0.0
fika_sha=\9f46454e5eb3250c13c18c9c30877584fb1e5b2f822612e152493b75794b5ac4
if [ ! -f lib/fika/Fika.Core.dll ]; then
  mkdir -p lib/fika
  curl -fsSL -o lib/fika/fika.zip "https://github.com/project-fika/Fika-Plugin/releases/download/v$fika/Fika.Release.$fika.zip"
  echo "$fika_sha *lib/fika/fika.zip" | sha256sum -c -
  unzip -qoj lib/fika/fika.zip 'BepInEx/plugins/Fika/Fika.Core.dll' -d lib/fika
fi

# Ohne den NuGet-Server von SPT kommen dessen Pakete aus einem eigenen Ordner
if [ -n "${SPT_NUGET:-}" ]; then
  mkdir -p artifacts
  sed "s#https://nuget.sp-tushonka.com/v3/index.json#$SPT_NUGET#" nuget.config > artifacts/nuget.config
  export RestoreConfigFile="$PWD/artifacts/nuget.config"
  command -v cygpath > /dev/null && RestoreConfigFile=$(cygpath -m "$RestoreConfigFile")
fi

dotnet build mods/Hideout.ServerMod -c Release --nologo -v q
dotnet build mods/Hideout.ClientMod -c Release --nologo -v q
mkdir -p artifacts/mods
cp mods/Hideout.ServerMod/bin/Release/HideoutControl.Server.dll mods/Hideout.ClientMod/bin/Release/HideoutControl.Client.dll artifacts/mods/

dotnet build src/Hideout.App -c Release --nologo -v q
dotnet run --project tests/Hideout.Tests -c Release -- -trait- "Category=Live"

if [ "${1:-}" = publish ]; then
  for rid in win-x64 linux-x64; do
    dotnet publish src/Hideout.App -c Release -r $rid --self-contained --nologo -v q -o artifacts/$rid \
      -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
  done
  mkdir -p artifacts/release
  cp artifacts/win-x64/HideoutControl.exe artifacts/release/
  cp artifacts/linux-x64/HideoutControl artifacts/release/HideoutControl-linux-x64
  ls -la artifacts/release
fi
