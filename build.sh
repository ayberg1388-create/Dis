#!/bin/sh
# Сборка exe на Linux/macOS (нужен mono: apt install mono-devel)
set -e
cd "$(dirname "$0")"
mkdir -p release
mcs -sdk:4.5 -langversion:6 -optimize+ -target:winexe -platform:anycpu -win32icon:src/app.ico -out:release/WLN-KD-C1.exe \
  -r:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Management.dll src/*.cs
