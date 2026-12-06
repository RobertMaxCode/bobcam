#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
CSC="/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe"
OUT="$ROOT/build"
OUTW="$(cygpath -w "$OUT")"
MANIFESTW="$(cygpath -w "$ROOT/app.manifest")"
ICOW="$(cygpath -w "$ROOT/bobcam.ico")"

rm -rf "$OUT"
mkdir -p "$OUT"
cd "$ROOT"

MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' "$CSC" /nologo /target:winexe /platform:anycpu /codepage:65001 \
    "/win32manifest:$MANIFESTW" \
    "/win32icon:$ICOW" \
    "/out:$OUTW\\bobcam.exe" \
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll \
    /r:System.Windows.Forms.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll \
    Program.cs MainForm.cs VideoPanel.cs Net.cs Video.cs VirtualCamera.cs

ls -lh "$OUT/bobcam.exe"
echo "EXE listo: $OUT/bobcam.exe"
