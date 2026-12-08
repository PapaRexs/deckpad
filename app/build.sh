#!/bin/sh
# Builds bin/DeckPad.exe with the Roslyn compiler and .NET Framework 4.8 reference assemblies.
set -e
cd "$(dirname "$0")"
R=../tools/refs-net48/build/.NETFramework/v4.8
mkdir -p bin
../tools/roslyn/tasks/net472/csc.exe -nologo -noconfig -nostdlib -target:winexe -optimize+ -langversion:latest \
  -out:bin/DeckPad.exe -win32icon:assets/deckpad.ico -win32manifest:app.manifest \
  -r:$R/mscorlib.dll -r:$R/System.dll -r:$R/System.Core.dll -r:$R/System.Drawing.dll \
  -r:$R/System.Windows.Forms.dll -r:$R/System.Web.Extensions.dll -r:$R/Microsoft.CSharp.dll \
  -r:$R/Microsoft.VisualBasic.dll -r:$R/System.IO.Compression.dll -r:$R/System.IO.Compression.FileSystem.dll \
  src/*.cs
