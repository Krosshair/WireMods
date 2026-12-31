# Showcase GIF

Draws Valheim's own UI prefabs in a scratch Unity project (`%LOCALAPPDATA%\Temp\SmoothUIRender`) and writes `images/showcase.webp`.
Needs the exported game in `ValheimSOURCE`, Unity 6000.0.85f2 and ffmpeg. No game files are kept here.

First time, or after the temp folder is cleared (in this order):

1. `python setup.py`
2. `python mapdata.py <character> <world>` (only reads them)
3. From `ValheimSOURCE/ValheimProject/ExportedProject/Assets`: `python <this folder>/gamedata.py`
4. `python fields.py`

Then, every time: `bash render.sh`
