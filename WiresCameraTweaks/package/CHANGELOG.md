# Changelog

## 0.4.3

* Fixed: depth of field focuses on things right in front of your character too, like a chair or an open gate.
* Changed: when you look at your character from the front, they are in focus from closer up too.
* Added: depth of field adapts to what you're looking at. When you could be looking at your character or past them, like from behind, both stay sharp and the rest blurs less.
* Fixed: hard, shimmering lines at the outlines of blurred things, and around sharp things in front of a blurred background.

## 0.4.2

* Changed: depth of field blurs in both directions from what you look at, like a camera. Things nearer than that blur too, your own character included. Near Blur turns that side off.
* Added: when you look at your character from the front, with their head near the middle of the screen, the focus moves to them. Look past them, or somewhere their head can turn to as well, and it goes back to what's in the middle of the screen.
* Changed: the outlines of blurred things in front are soft like in a real lens, and the blur grows evenly the closer something is.
* Changed: with a first person mod, the focus is on what you look at, close things too, and your hands and weapon blur like anything else that near.
* Changed: Aperture is now the real opening of the lens, so the same number blurs half as wide as before. For the old strength, double it (27 instead of 13.5).

## 0.4.1

* Fixed: repeated outlines next to the edges of things, like a tower against the sky, when turning the camera quickly with motion blur on.
* Changed: the camera shake settings are listed in a sensible order, starting with Enabled.

## 0.4.0

* Added motion blur that replaces Valheim's while Motion Blur is on in the graphics settings. Moving things now blur softly past their edges instead of keeping a hard, jagged outline.
* Turning and moving the camera blurs much less than in Valheim. Things that move, like swings, creatures and arrows, blur as much as before.
* Added "5 - Motion Blur" config: Enabled, Strength, Camera Blur.

## 0.3.0

* Fixed: haze over things only a little out of focus. They now get a small, clean blur.
* Changed: focus goes to what is in the middle of the screen, like a camera's centre autofocus point, instead of an average of a wide area. What you look at is in focus, and what's behind it blurs as much as it should.
* Changed: depth of field is drawn before bloom, tonemapping and film grain. Blurred lights keep their brightness as round discs, and the grain is no longer blurred.
* Changed: if your own character is all there is in the middle of the screen, focus stays where it was.
* Changed: Aperture is now 13.5 mm by default (was 30). If yours was still at 30 it moves over; any other value is kept. The setting is now called "Aperture (mm)".
* Fixed: settings left over from old versions stayed in the config file.

## 0.2.2

* Changed: depth of field is lighter on the GPU, most where little is blurred. The picture is the same.
* Changed: depth of field now grows smoothly from the point of focus. A thing only slightly out of focus gets a small blur instead of none until it is further away.
* Fixed: dark rings around blurred things, where the blur meets what is in focus.

## 0.2.1

* Added Wide Lens (off by default): a wider field of view with barrel distortion, which magnifies the centre a little and keeps the edges where they were. Config "4 - Wide Lens": Enabled, Extra FOV (default +10), Barrel Distortion.

## 0.2.0

* Added a lens Depth of Field, used while the in-game Depth of Field setting is on. Blur works like a real lens: looking at something close softens what's behind it, looking into the distance blurs nothing.
* Focus comes from the area around the screen centre instead of a single point, so thin things crossing the centre don't make it jump. Your own character is ignored.
* Added near blur for things between the camera and your character, like grass right at the lens. Your character never blurs.
* Focus moves in about a fifth of a second, the same at any frame rate.
* Blur is a lens blur with round bokeh: blurred foreground spreads softly over what's behind it, background never bleeds forward.
* Quality setting: the new lens blur (default), or Valheim's blur with smoother focus.
* Added "3 - Depth of Field" config: Enabled, Quality, Blur In Time, Clear Time, Near Blur, Aperture.

## 0.1.0

* Renamed Wire's Shake it Up (Thunderstore/Hexium reupload and deprecate old, Nexusmods just renamed) to Wire's Camera Tweaks. Kept the full Wire's Shake It Up camera-shake rework and configuration.
* Kept smooth manual mouse-wheel/controller zoom.
* Kept smooth automatic zoom-out recovery after camera collision.

