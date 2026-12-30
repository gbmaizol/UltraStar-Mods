#!/bin/bash
# Builds TvView.dll from the folder "source" against the installed game, without Unity.
#   GAME  the folder of the game
#   CSC   the C# compiler, if there is no command "csc": for example CSC="dotnet /path/to/csc.dll", with the file from the NuGet package
#         Microsoft.Net.Compilers.Toolset
cd "$(dirname "$0")" || exit 1
GAME="${GAME:-$HOME/Applications/UltraStarPlay}"; new="$(mktemp -d)"; trap 'rm -rf "$new"' EXIT
{ echo "-nostdlib+ -target:library -langversion:9.0 -optimize+ -deterministic+ -nologo -warn:0 -debug- -out:\"$new/TvView.dll\""
  for part in "$GAME/UltraStar Play_Data/Managed/"*.dll; do echo "-r:\"$part\""; done
  for file in source/*.cs; do echo "\"$file\""; done; } > "$new/arguments"
${CSC:-csc} -noconfig "@$new/arguments" && cp "$new/TvView.dll" . && ls -l TvView.dll
