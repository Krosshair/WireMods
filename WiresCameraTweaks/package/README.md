# Wire's Camera Tweaks

Better depth of field and motion blur, less annoying camera shake and smooth zoom. Client side.

![Wire's Camera Tweaks](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresCameraTweaks/images/lensblur.jpg)

## Depth of field

Valheim's depth of field can't focus on anything closer than 15 metres, so it does very little indoors. This replaces it with one that works like a camera: it focuses on whatever is in the middle of your screen, and things blur more the further they are from that. If you look into the distance, the distance is sharp.

It works on enemies too. When you look at your character from the front, it focuses on them. From behind you could be looking at them or past them, so both stay sharp and the rest blurs less. Zoom in close behind them and they go soft, because then you're looking past them. If you don't like that, turn off Near Blur and only things further away blur.

You need Depth of Field turned on in Valheim's graphics settings. If it's too strong or too weak, change Aperture in the config (default 13.5, higher blurs more). If you'd rather have Valheim's blur, set Quality to Vanilla.

It costs about 0.2 to 0.3 ms per frame on my RTX 4090 at 3440x1440, and more on slower cards.

## Motion blur

With Valheim's motion blur, moving things keep a hard, jagged outline. Here swings, creatures and arrows blur softly past their edges, the way they would on camera.

Turning the camera only blurs the picture a little. If you want more or none, change Camera Blur in the config (default 0.25, 0 is off, 1 is as much as Valheim). Your own character stays sharp while you turn.

You need Motion Blur turned on in Valheim's graphics settings.

## Camera shake

Weaker than Valheim's. Small hits give a short kick away from where they landed, and big ones shake slower and lower. You can change the strength or turn it off.

## Zoom

Zooming with the mouse wheel or controller is smooth instead of stepped. When a wall pushes the camera in, it moves back out smoothly too.

## Wide Lens

Off by default. Adds 10 degrees of FOV and some barrel distortion, so you see more without everything in the middle getting tiny. Both can be adjusted.

## Other mods

Works with RenoDX. The blurred lights get brighter with HDR.

Disclaimer: development is AI assisted. Not fully human or AI.

Donations: [ko-fi.com/krosshair](https://ko-fi.com/krosshair)
