# Renders images/showcase.webp. Run from Git Bash; steps in README.md.
set -e
HERE="$(cd "$(dirname "$0")" && pwd)"
R="$(cygpath -m "$LOCALAPPDATA/Temp/SmoothUIRender")"
cp -r "$HERE/unity/." "$R/proj/Assets/"
rm -f "$R/proj/out/menus/"*.png
CLIPS=menus /d/Unity/6000.0.85f2/Editor/Unity.exe -batchmode -quit -force-d3d11 -projectPath "$R/proj" -executeMethod Clips.Run -logFile "$R/proj.log" </dev/null || { grep "error CS" "$R/proj.log" | sort -u | head; exit 1; }
cd "$R" && python -I "$HERE/mux.py" "$HERE/../images/showcase.webp" 70
