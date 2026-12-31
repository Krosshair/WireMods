# Renders images/showcase.webp. Run from Git Bash; steps in README.md.
set -e
HERE="$(cd "$(dirname "$0")" && pwd)"
R="$(cygpath -m "$LOCALAPPDATA/Temp/NotificationRender")"
P="$R/proj"
mkdir -p "$P/Assets/Editor/Mod"
cp "$HERE/unity/Editor/"*.cs "$P/Assets/Editor/"
for f in NotificationSystem CompactFormat CompactV11 CompactLocalization ContextIcons; do cp "$HERE/../src/$f.cs" "$P/Assets/Editor/Mod/"; done
cp "$HERE/icon_bg.png" "$P/"
rm -rf "$P/out"
/d/Unity/6000.0.85f2/Editor/Unity.exe -batchmode -quit -force-d3d11 -projectPath "$P" -executeMethod Clip.Run -logFile "$R/proj.log" </dev/null || { grep "error CS" "$R/proj.log" | sort -u | head; exit 1; }
grep -q "^done" "$P/clip.log" || { tail -20 "$P/clip.log"; exit 1; }
if [ -n "$ICON" ]; then
  # ICON=1: the mod icon, 256x256: the stack over the screen corner it covers (icon_bg.png is that much of a screenshot)
  ffmpeg -v error -y -i "$P/out/icon.png" -vf "scale=256:256:flags=lanczos" -frames:v 1 "$HERE/../package/icon.png"
  exit 0
fi
[ -z "$STILL" ] || exit 0
mkdir -p "$HERE/../images"
cd "$R" && python -I "$HERE/../../WiresSmoothUI/assets/mux.py" "$HERE/../images/showcase.webp" 80 1030 510 proj/out/frames
