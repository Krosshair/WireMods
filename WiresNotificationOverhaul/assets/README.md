# Showcase GIF

Runs the mod's own notification code in a scratch Unity project (`%LOCALAPPDATA%\Temp\NotificationRender`)
and writes `images/showcase.webp` on its default settings.
Needs the exported game in `ValheimSOURCE`, Unity 6000.0.85f2, ffmpeg and `WiresSmoothUI/assets`.
No game files are kept here.

First time, or after the temp folder is cleared: `python setup.py`

Then, every time: `bash render.sh` (`STILL=3,9,13 bash render.sh` only draws those seconds).

`ICON=1 bash render.sh` draws `package/icon.png` instead.

`python -I icon_bg.py` rebuilds `icon_bg.png` from `icon_scene.png`, the screenshot the icon sits on.
