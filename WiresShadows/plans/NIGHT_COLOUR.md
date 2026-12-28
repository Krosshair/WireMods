# Why nights look less cold with GI on (2026-12-24)

Investigation only, nothing in the mod was changed.

## Answer
- **His guess is right.** On a Clear night, 78% (moonlit) to 95% (shade) of the blue Valheim puts on surfaces is, on average, its flat ambient light. GI replaces that with sky that has to reach the surface, and most of it doesn't: shade gets 26% of it, rooms almost none.
- GI's night sky is as bright as Valheim's ambient. It isn't dimmer. It is a little less blue in Clear, and clearly less blue in Snow.
- Outdoors the blue is lost because less sky arrives. Indoors it is gone, and only the warm bounce of torches is left. The torches don't take the blue away: without them those rooms would be black.
- No option can bring the cold back into a closed room. No sky or moonlight gets in there, so anything that did would be a floor.

## How it was measured
- Valheim's values: `Scenes/main.unity`, EnvMan's setups, mixed as `EnvMan.SetEnv` does. Midnight.
- GI: the mod's own grid shaders and lookup on the Enngard base, 129 lights on. Light on a white surface, linear, before the surface's colour and Valheim's grading.
- Sky, moon and point lights were measured one at a time. Together they give the full result to within 0.003.
- Sky colour: Valheim's own skybox and cloud shaders, read as `SkyTone.cs` reads them.
- Places picked by rule: open ground, shade (middle of all places out of the moon), a floor 1.6 m from a window, a floor no sky ray reaches with a wall torch 3.2 m away.
- r/b is red divided by blue: lower is colder. Brightness is luminance.

## Valheim's night values (linear)
| Weather | Ambient | r/b | Moon | Sky as drawn, brightness | r/b |
|---|---|---|---|---|---|
| Clear (Meadows; Plains' Heath clear has the same ambient and moon) | .105 .111 .201 | .52 | .109 .122 .201 | .012 | .61 |
| DeepForest Mist | .032 .108 .175 | .18 | .204 .301 .624 | .018 | .37 |
| Snow | .100 .108 .201 | .50 | .021 .023 .033 | .010 | .81 |
| Rain | .121 .121 .121 | 1.00 | .041 .045 .065 | .024 | .61 |

The drawn night sky is 5 to 12 times darker than the ambient light. GI already gives it the ambient's brightness, and only takes its colour.

## Clear night, level surface (r g b)
| Place | Valheim: ambient + moon | GI: sky | GI: moon | GI: point | GI total | r/b | Blue left |
|---|---|---|---|---|---|---|---|
| Open ground | .182 .198 .343 | .121 .118 .197 | .062 .069 .114 | 0 | .183 .187 .311 | .53 -> .59 | 91% |
| Shade outside | .120 .129 .229 | .036 .034 .056 | .000 .000 .000 | .002 .000 .000 | .038 .035 .056 | .52 -> .67 | 25% |
| Room, by a window | .120 .129 .229 | .000 .000 .000 | 0 | .129 .028 .008 | .129 .028 .008 | .52 -> 15.5 | 4% |
| Closed room, torch | .120 .129 .229 | 0 | 0 | .098 .023 .010 | .098 .023 .010 | .52 -> 9.7 | 4% |

- "Point" is only the bounce. The torches' direct light is the same with GI on and off. With it, by the window: r/b 2.5 -> 5.5. In the closed room: 1.3 -> 2.0.
- Valheim's figure in shade and rooms includes the fifth of the moon it lets through shadows.

## Averages, floors and walls together
| | Weather | Valheim blue | GI blue | r/b |
|---|---|---|---|---|
| Moonlit (18 places) | Clear | .258 | .151 | .53 -> .61 |
| | DeepForest Mist | .352 | .270 | .26 -> .36 |
| | Snow | .210 | .079 | .51 -> .82 |
| | Rain | .139 | .104 | .95 -> .64 |
| Shade (10) | Clear | .212 | .049 | .52 -> .73 |
| | DeepForest Mist | .211 | .060 | .21 -> .47 |
| | Snow | .203 | .034 | .50 -> .97 |
| | Rain | .125 | .042 | .99 -> .75 |
| Under a roof (163) | Clear | .213 | .010 | .52 -> 6.8 |
| | DeepForest Mist | .213 | .013 | .21 -> 5.2 |
| | Snow | .203 | .008 | .50 -> 8.9 |
| | Rain | .125 | .009 | .99 -> 7.8 |

Rain nights are the exception outdoors: GI makes their colour colder than Valheim's grey, though darker.

## Where the blue goes
| Blue lost | Sky that doesn't arrive | GI's sky colour | Moon | Given back by lamps |
|---|---|---|---|---|
| Clear, moonlit .107 | .103 | .008 | -.004 | .000 |
| Clear, shade .163 | .156 | .004 | .005 | .001 |
| Clear, roofed .203 | .196 | .000 | .011 | .004 |
| Snow, moonlit .131 | .103 | .028 | .000 | .000 |
| Snow, shade .168 | .156 | .013 | .001 | .001 |

- **Less blue?** Yes, a little. At the same brightness Clear has 8% less blue and 8% more red than the ambient. Snow has 29% less blue. DeepForest Mist has the same blue but twice the red.
- **Dimmer?** No, the source is as bright. What arrives is dimmer.
- **Blocked?** Yes, this is 96-97% of the loss in Clear weather.
- **Outweighed by warm bounce?** Only as hue, indoors: bounce there is .064 red against .005 blue from the sky. It doesn't remove blue.

## Options
### A. Give the dark part of the night sky Valheim's ambient colour
- Now the drawn sky's colour is stretched over all of the ambient's brightness. At night that is about 10 times more light than is drawn.
- A: the drawn sky counts for as much light as it is drawn with. The rest keeps Valheim's ambient colour. Same brightness as now. No night switch, it follows the sky by itself.
- Night, shade r/b: Clear .73 -> .65, DeepForest Mist .47 -> .32, Snow .97 -> .65 (blue +35%). Open ground is back to Valheim's hue: Clear .54, DeepForest Mist .29, Snow .53.
- Rain nights get greyer, as in Valheim: .75 -> 1.07 in shade.
- Day: little. Clear noon red -4%, blue +1.5%. Clear morning under 1%. DeepForest Mist noon red -12%, Snow noon red -9%. Strongest around dusk: at .80 of the day, blue +30% in Clear.
- Cost per frame: none on the GPU, a few multiplications on the CPU. C# only, no bundle.
- Values: Valheim's ambient colour and the drawn sky's brightness, which SkyTone reads and throws away today.
- It softens "shade is the sky's actual colour" for the light the drawn sky doesn't account for.

### B. Match Valheim's light on a whole object, not only on level ground
- GI's sky is set so that level open ground gets Valheim's ambient. Valheim gives it to every side. Under an open sky, all sides together get (1 + ground brightness) / 2 of it, so GI is short by 2 / (1 + ground brightness): 1.77 on Meadows grass, 1.36 on snow.
- With A, in Clear: blue on moonlit places .151 -> .233 (Valheim .258), in shade .049 -> .087 (Valheim .212). Rooms: no visible change.
- Open level ground gets brighter than Valheim: +36% on a Clear night, about +12% at Clear noon. The sky's own light in shade rises 77% by day too. That changes his "open sky = Valheim ambient" rule.
- Cost per frame: none on the GPU. Needs the average ground brightness (from GroundColour.cs).
- Not a floor: where no sky reaches it adds nothing.

### C. Light from the part of the sky a surface sees (not worth it for this)
- Each ray that reaches the sky takes the drawn sky's colour and brightness in its direction.
- Clear night: moonlit blue .151 -> .173, shade unchanged (.049 -> .048), under a roof .010 -> .012. Roofed places with small openings get 47-60% more sky light on average, but it depends on what they face: one spot got less than half. All of it is still a few percent of the ambient.
- By day (Clear noon) shade changes by 0 to -10%, roofed places with small openings gain 27-45%.
- Cost: the rays are read again whenever the sky changes, .11 ms a frame while it does (figure from MOD_CONTEXT, not measured here), and a shader and bundle change.

### Recommendation
**A first, by itself.** It fixes the colour, costs nothing and hardly touches the day. It doesn't bring back the brightness: in the Clear pictures A alone is hard to tell from now, in Snow the numbers move most. Then B, if he wants shade brighter and accepts open ground above Valheim's. Dark rooms without blue are what GI without a floor means.

## Pictures
`D:\WireMods\WiresGI\proto\out\night\`, Clear midnight, Valheim's grading, no fog:
- Pairs: `shade_gi_off.png` / `shade_gi_on.png`, `closed_gi_off.png` / `closed_gi_on.png`, also `open_` and `window_`.
- `sheet.png`: Valheim, GI now, A, A+B from left to right; open, shade, window, closed from top to bottom.
- The blue is easiest to see on stone in `shade` and `closed`. Average picture lightness (L*) off -> on: open 7.9 -> 6.0, shade 6.8 -> 2.6, window 25.2 -> 23.2, closed 14.2 -> 11.4.

## Not proven
- Only Enngard, only midnight for the light. The other weathers use the same base, not their own biomes.
- Which place or weather he meant. The result fits all but the hue of rain nights.
- No capture from the game was compared. The pictures leave out fog, AO and reflections.
- The ground is one green for the whole base, not the real ground material.
- That A looks right: only its colour is measured.

## Noticed on the way (not fixed)
- Small openings: indoors, near windows, GI gets 43% of the sky light that rays through the real models give (roofed places with more than 10% sky: 92-96%). Likely the 25 cm cells narrowing window holes (guess, not checked). It is under 1% of the ambient, so not the cause here, but it could matter by day.
- `SkyRaster.cs` hands the sky `color.linear * intensity`. Valheim's project has `m_LightsUseLinearIntensity: 0`, where Unity uses `(color * intensity).linear`. No difference on a Clear night. At Clear noon it makes the drawn sky r/b .50 where Unity's way gives .65. It also feeds the sky in the water. Not checked against a capture.

## Test files
`WiresGI/proto/out/night/`: `table.txt`, `options.txt`, `openings.txt`, `parts.csv`, `sky.csv`. Code in `test/`: put `*.cs.txt` in `Assets/Editor` and `*.compute.txt` in `Assets` without `.txt`, then `bash out/night/run.sh NightSky`, `NightGi`, `NightView`, and `node tools/nighttable.js`, `nightoptions.js`, `nightopen.js`.
