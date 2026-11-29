# Avi Creator Essentials

Unity editor tools for VRChat avatar creators:

- **Avatar Painter**: paint textures directly on your avatar in 3D or on the flat texture in 2D, with layers, masks, emission painting and no visible seams.
- **Bone Posing**: Blender-style bones drawn over your avatar in the Scene view. Click a bone, rotate it, and record it with Unity's Animation window.
- **Outline & Optimize**: add a toon outline to any avatar (any shader, Quest included) and shrink its textures.

Made for the VRChat Creator Companion's Unity version (2022.3) with the Built-in Render Pipeline. It works with Poiyomi, lilToon, Standard and most other avatar shaders.

## Install

Pick one:

- **VRChat Creator Companion (recommended, easiest to update):** open the [listing page](https://rechoraccoon.github.io/Avi-Creator-Essentials-Unity-Plugin/) and press **Add to VRChat Creator Companion**. Then, in the VCC, open your project's *Manage Project* page and add **Avi Creator Essentials**.
- **Package Manager:** Window › Package Manager › **+** › *Add package from git URL…* and paste:
  ```
  https://github.com/RechoRaccoon/Avi-Creator-Essentials-Unity-Plugin.git
  ```
- **Download:** grab the zip from [Releases](https://github.com/RechoRaccoon/Avi-Creator-Essentials-Unity-Plugin/releases), unzip it, and drag the folder into your project's `Assets` folder.

Everything is editor-only, so it never ends up in an avatar upload.

### Updating

The tool checks GitHub once a day. When a new version is out, an **Update** button appears in the painter's toolbar (and at the bottom of the Viewport section). What it does depends on how you installed:

- **VCC:** press the update arrow next to Avi Creator Essentials on your project's *Manage Project* page.
- **Git URL:** the button updates it for you.
- **Manual copy:** the button offers to switch you to the VCC listing, so future updates are one click.

## Ear Shaper

Open it from **Tools › Avi Creator Essentials › Ear Shaper (Bunny Ears)…**, or right-click a mesh in the Hierarchy › **Avi Creator Essentials › Reshape Ears…**. It reshapes ears (for example cat ears into bunny ears) on the mesh itself, without touching bones, bone weights or UVs.

1. Pick the avatar root, add the mesh(es) that contain the ears (the head/body mesh, plus a separate hair or ear mesh if the fluff is on one), and press **Start shaping**. If it says the mesh isn't readable, press the Read/Write button it shows.
2. **Parts**: the ear and its inner fluff are separate parts, each with its own selection and settings. The dot picks the part you are editing.
3. **Select**: paint over the ears (left-drag, **Ctrl** removes), or use the **Linked** tool / the **L** key to take a whole UV island or connected mesh part at once (Shift+L removes), or press **Find ear bones** then **Select vertices weighted to these bones**. Symmetry does both ears at once. **Blend into surroundings** controls how softly each part's change fades out.
4. **Shape**: for an Ear part, drag the arrow at the tip (or use **Length**), raise **Bunny profile** to turn the pointed triangle into a rounded oval, and use Width, Thickness, Curl, Bend, Twist and Tilt to taste. For an Inner fluff part, set how much it stretches with the ear, where it starts and ends, its width, thickness, and how far it sits in the ear.
5. **Sculpt**: Grab, Smooth and Inflate (Shift deflates) for hand finishing. It is its own layer, so you can still change the sliders afterwards. Untick **Show selection colours** (or press **H** in the Scene view) to see the ears without the coloured tint.
6. **Finish**: choose **Blend shape** (the original ears are kept and the bunny ears are a shape you can toggle in-game, on by default) or **Bake**. The new mesh is saved in `Assets/Avi Creator Essentials Data/Generated/EarShaper` and the original mesh is not changed.

To adjust later, add the same mesh again and press **Resume shaping**. Keep the `…_EarShaperSettings.asset` file that was saved next to the mesh; it holds your parts, selections, sliders and sculpting.

Because bone weights stay where they are, the ears keep moving with your ear bones. Stretching ears stretches their texture, which you can repaint in the Avatar Painter.

## Tail Shaper

Open it from **Tools › Avi Creator Essentials › Tail Shaper (Bunny Tail)…**, or right-click a mesh in the Hierarchy › **Avi Creator Essentials › Reshape Tail…**. It turns a long tail into a short, smooth, round bunny tail on the mesh itself. UVs stay as they are.

1. Pick the avatar root, add the mesh with the tail (and a separate fluff mesh if there is one), and press **Start shaping**.
2. **Select**: press **Find tail bones**, then **Select tail from bones (and find the fluff)**. The main tail surface turns orange (Tail) and the separate tufts green (Fluff). The rest of any half-selected mesh piece (like the tail's root inside the body) is included too; **Complete half-selected mesh pieces** does that by hand. Fix anything with the brush or with **L** / **Shift+L** over a piece, switching between Tail and Fluff at the top. If tufts are modelled into the tail itself, tick **Also take bumps on the tail as fluff** and set **Bump detection**.
3. **Shape**: the tail surface is spread evenly over a smooth ball. A tail that is its own mesh piece becomes a whole ball sunk into the body (**Depth**, **Narrower at the body**, **Sink into the body**, **Move down**); a tail joined to the body keeps its root ring. Also **Size** (or drag the arrow at the far end), **Width**, **Smooth / round**, **Bunny tail amount**, **Tilt** and **Turn**. The fluff tufts get even sizes and flow down over the ball (**Size**, **Where on the ball**, **Spread around**, **Flow down / back**, **Lift tips**), or tick **Hide the fluff**. If the ball ends up at the wrong end, tick **Swap root and tip**. Untick **Show selection colours** (or press **H** in the Scene view) to see the real result without the orange and green tint.
4. **Polygons and bones**: **Tail polygons (%)** reduces the polygons of the tail surface (needs **Save as: Bake**). **Simplify tail bones** (on by default) adds one `BunnyTail_Ball` bone at the tail's root and weights the tail to it instead of the long chain, so the ball moves as one piece; if the tail had a PhysBone, a copy goes onto the ball bone and the old one is turned off.
5. **Finish**: **Blend shape** (on by default, toggle it in-game) or **Bake**. The new mesh is saved in `Assets/Avi Creator Essentials Data/Generated/TailShaper`. Add the same mesh again and press **Resume shaping** to adjust later; keep the `…_TailShaperSettings.asset` file.

## Polygon Hider

Open it from **Tools › Avi Creator Essentials › Remove or Hide Polygons…**, or right-click a mesh › **Avi Creator Essentials › Remove or Hide Polygons…**. Use it to get rid of parts of a model such as a tail, hair strands, saber teeth or a horn, or to make pieces like hair strands bigger, longer or thinner.

1. Add the mesh(es) and press **Start selecting**.
2. At the top, pick what you're selecting: **Remove / hide** (red) or **Resize** (blue).
3. Hover a piece and press **L** to select the whole connected piece (**Shift+L** removes), or click with the Linked tool (Ctrl+click removes). **Link by** Mesh part takes everything connected; UV island stops at UV seams. The **Brush** paints single polygons. Grow, Shrink, Invert, the material buttons and Symmetry help, and **Preview without the selection** shows the result (and lets you pick what was behind).
4. For blue pieces, set **Size**, **Length** and **Width**; the Scene view shows it live. Each piece scales from where it joins the head or body.
5. For red pieces, **Remove** deletes them from the new mesh. **Hide** keeps them and adds a blend shape (100 = hidden) for an in-game toggle.
6. **Apply** does both. The new mesh is saved in `Assets/Avi Creator Essentials Data/Generated/PolygonHider` and the original is never changed. Add the same mesh again and press **Resume** to change the selections; applying again makes a new mesh file.

## Avatar Painter

Open it from **Tools › Avi Creator Essentials › Avatar Painter**, or right-click your avatar in the Hierarchy › **Avi Creator Essentials › Paint This Avatar**. Then press **Start painting**.

The painter works on a private copy of your avatar. Your scene, materials and textures are not touched until you press **Bake**.

**Basics**

| Do this | How |
| --- | --- |
| Paint / erase | Left-drag. **B** brush, **E** eraser |
| Orbit / pan / zoom | Right-drag / middle-drag (or Shift+right-drag) / scroll |
| Brush size | **[** **]**, Ctrl+scroll (down grows), or Ctrl+right-drag |
| Quick color | Right-click (without dragging) for a color wheel with your recent colors |
| Move part of a layer | **V**, draw around it (or click a color), drag / scale / rotate / warp, **Enter** to apply |
| Steadier lines | Brush → Stabilizer: set the intensity, Smooth or Rope mode |
| Opacity | **1** … **0** |
| Fill an area | **G**, then click a UV island, mesh part, material or similar color |
| Recolor one color | **C**, then click a color — every pixel of that color is recoloured to the color wheel's color; Shift-click adds to the selection, Ctrl-click takes away |
| Change the major colors | Major colors tool: **Detect major colors** lists the big colors of the material, then change each one from the list |
| 3D gradient | **D**, then drag across the model |
| Pick a color | **I**, then click |
| Undo / redo | Ctrl+Z / Ctrl+Y |
| Save | Ctrl+S |

- **Brush size is in centimetres on the model**, so it doesn't change with zoom or UV layout.
- **No seams:** paint is worked out from the 3D surface, so both sides of a UV seam match exactly.
- **Only visible surfaces** stops paint from going through to hidden areas such as the inside of sleeves. Turn it off under Brush › Projection.
- **Symmetry** (top bar) mirrors your strokes left to right.
- **Whole model** (Brush section, on by default): brushes, gradients and stars carry on across every material that uses the same kind of texture, each on its own selected layer, so you can paint over the entire avatar. Turn it off to paint only the textures selected in Materials.
- **Several textures at once:** Ctrl-click textures in the Materials section (Shift-click for a range), for example a material's base color and its emission. Brushes, gradients and stars then paint all of them; in the texture view, the selected textures of the same material are painted together.

**Painting like paint.** Brush › **Paint** turns on **Wet paint**: overlapping dabs build up like real paint instead of laying down one flat color, and strokes can carry texture:

- **Bristles** streak the stroke with separate bristle lines running along it (**Bristle detail** goes from a few thick ones to many fine ones). This works with any tip.
- **Color mixing** makes the brush pick up the colors it passes over and drag them along, so dark fur blends into glowing green the way it does in a painting.
- **Color variation** gives each bristle a slightly lighter or darker shade.
- **Canvas grain** adds a rough texture the paint catches on. It is fixed to the model, so strokes on top of each other share it.
- **Taper start / Taper end** make strokes thin to a point without a pen, for fur and hair. The tapered end appears when you let go.
- The presets (**Fur strokes**, **Fur tufts**, **Oil paint**, **Soft blend**, **Plain**) are good starting points.

New tips made of thin lines: **Bristles**, **Dry Brush**, **Fur Strands** and **Fur Tuft** (a clump of pointed hairs, for fluffy edges). They always turn with the stroke.

**3D gradients.** Press **D** (Gradient tool) and drag across the model from where the gradient starts to where it ends. It is laid out in 3D on the model, not on the texture, so it flows smoothly across UV seams. Choose **Linear**, **Radial** (spreads out in a sphere from where you start) or **Reflected**, and fade the paint color out or blend it into the second color. It paints the selected layer or mask of every texture it reaches (see *Whole model* below) and stays inside a UV selection. With **Symmetry** on (top bar), the gradient is mirrored on the other side of the model too.

**Stars and space looks.** The **Stars** section scatters glowing stars over the model: tiny specks and bigger stars with soft halos, four-point sparkles, two star colors and optional nebula clouds. They are placed in 3D on the avatar's rest pose (like Local Pos), so they spread evenly across UV seams, and baked into a new layer, so they stay stuck to the model and work in any shader. With **Glow** on, they also go on the emission texture so they shine in the dark. The new layer updates live while you change the settings (until you do something else); add a mask to keep stars only where you want them.

Stars that shift as you look around (parallax, matcap, World Pos) are worked out live by the avatar's shader, so they can't be painted into a texture. For those, **Save tiling texture…** makes a seamless star texture for a parallax or Local / World Pos slot, and **Save matcap…** makes a star matcap with a glowing rim to add on top (Add or Screen blend).

**Layers.** Paint layers, fill layers (solid color revealed where you paint) and image layers, with blend modes, opacity and masks. Right-click a layer for every option, and drag layers to reorder them. Right-click a layer to save just that layer as a PNG image, or copy it onto the material's emission texture so it glows.

**Emission.** Every material with an emission slot has a **Base color / Emission** switch above its layers. The sun button in the toolbar shows only what glows.

**Audio Link.** If a material uses textures for Audio Link (an Audio Link mask, or the emission map and mask of an emission slot that has Audio Link switched on, as in Poiyomi's Emission 0-3), the switch above its layers gains a third button, **Audio Link**. Every one of those textures gets its own layers, and a **Texture** dropdown under the switch picks which one you are editing. The 3D view shows whatever your shader does with them, so use the texture view to see the artwork itself.

**Selecting UV areas.** Press **S** (Select tool). Click a UV island, or drag a box or lasso, in the texture view or on the model. Shift adds and Ctrl removes. **Alt+click** selects a whole loop of polygons, like Blender's Alt+click in face mode: it runs along the polygon edge nearest your click (click near a polygon's top or bottom edge for a horizontal loop, near its left or right edge for a vertical one) and carries on through opposite edges until it reaches a boundary or closes into a ring. Each Alt+click adds to what is already selected, and **Ctrl+Alt+click** takes a loop away again (Alt+drag still orbits or pans). Loops follow quads, so they work best on meshes built from quads. While something is selected, brushes, erasers and fills only paint inside it. Ctrl+D clears the selection, Ctrl+A selects everything and Ctrl+I inverts it. The **To emission** button (in the Select tool's options, or next to the selection count in the Layers section) copies the selected area's colors onto the emission texture as a new layer, so just the selected parts glow.

**Recoloring and matching colors.** Adjustment layers change the color of an area without painting over it, so shading, highlights and patterns stay. An adjustment layer changes only the layer directly below it (shown as "↓ … only" in the layer list); turn off **Only the layer below** in its panel to change everything below instead. Select an area first (**S**, then click a UV island), then press the adjustment button in the Layers section:

- **Recolor** gives the area a new overall color. While the layer is selected, the color wheel edits it live, so you can just pick colors until it looks right.
- **Hue / Saturation / Lightness** shifts the existing colors.
- **Match colors** makes the area look like another one, shade for shade (dark rim, mid tones and highlights all line up). Example for two different-colored eyes: select the eye you want to change, add a *Match colors* layer, then select the other eye and press **Use selected area as reference**.

**Recolor one color.** Press **C** (Color recolor tool) and click a color on the texture or the model. Every pixel of that color on the selected layer — within the **Tolerance** slider — gets its own Recolor layer, masked to just those pixels, so the two green sleeves change together even though they are separate islands. The layer takes the color wheel's color and follows it when you turn the wheel, while shading and detail stay; the texture view tints the selection red, and you can paint the mask to refine it. Click again to pick a different color for the same layer, **Shift**-click to add more colors to it, **Ctrl**-click to take colors away. The Adjust section can switch the layer to Hue/Saturation instead. **Merge down** in the tool's options bakes it into the layer below.

**Major colors.** Pick the Major colors tool (palette button in the tool rail) and press **Detect major colors**: it lists the big colors of the selected material — all the shades of the green count as one green, all the beige as one beige — each with how much of the material it covers. Change a color in the list and only that color changes, as its own Recolor layer; the dark folds stay dark and the lit parts stay light, and the area's average becomes exactly the color you picked, whether it is pale or deep. **Reset** removes that color's layer.

To make two sides identical instead, use **Mirror texture** in the Layers **⋯** menu: it copies the left half of the texture onto the right half (or any other direction) as a new layer. With an area selected, the **Mirror…** button next to the selection count copies just that area to its flipped spot on the texture. This works when the UV layout is symmetric, as on most avatars.

Each adjustment layer remembers its area, so you can stack one per eye, hide them, or change them later, like in Substance.

**Images.** Import a PNG or JPG from the Layers section. Place it on the texture, or project it onto the model like a sticker.

**Flattening a material.** Right-click a material in the Inspector (or open its ⋮ menu) → **Flatten to Main + Emission Textures (Avi Creator Essentials)…** combines the main texture and color, every normal map (baked in as shading) and the emission into one main texture and one emission texture on the avatar's UVs, and can make a flattened copy of the material that uses them. Effects the shader computes live (decals, color masking, hue shift, matcaps, rim light) aren't included.

**Filling a mask's shape with another texture.** Right-click a mask texture in the Project window › **Avi Creator Essentials › Fill Mask Shape With Texture…**, then pick or drop the texture to fill it with. It makes a new PNG next to the mask in the same shape, showing the new texture where the mask is white, opaque, or (for a colored image on black) anything that isn't black, and black everywhere else. You can pick whether the shape comes from the mask's alpha, brightness, everything that isn't black, or a single channel, invert it, tile the fill texture, and choose the color outside the shape (set its alpha to 0 for transparent).

**Baking a Local Pos / World Pos texture.** If your material already shows a texture or normal map with Poiyomi's *Local Pos* (or *World Pos*) UV mode, right-click the material in the Inspector (or open its ⋮ menu) and choose **Bake Local Pos to UV (Avi Creator Essentials)…**. It writes a normal UV texture that looks exactly like the shader shows it with the avatar standing still, but stays stuck to the model when it moves, and switches the material over to it.

**Wrapping a texture around the model (cardboard, fabric, scales...).** Shader options like Poiyomi's *World Pos* or *Local Pos* make a tiling texture flow over the model without UV seams, but it slides when the avatar moves. Layers › image button › **Wrap tiling texture around the model…** does the same projection once (pick the texture from the material's slots, the project or a file; a slot already set to Local Pos / World Pos is matched exactly), on the avatar's rest pose, and writes it into each material's own UV layout, so it looks the same but stays stuck to the model.

- Normal maps are detected automatically and go into each material's normal map slot (one is added if a material has none). They are converted to each mesh's tangent space, so the bumps light correctly everywhere, and the blend mode *Normal map combine* keeps the material's own normal detail underneath.
- Pick **Every material** so the pattern lines up across body and clothes. Edits to one copy change them all (turn off *Same settings on all materials* to change one alone).
- With the Image tool, drag on the model to slide the pattern, Shift-drag to scale it and Ctrl-drag to rotate it. The Image panel also has tile size, blend sharpness, one-side projection (Side / Top / Front, like a planar Local Pos), bump strength and a DirectX green-channel switch.
- Press **Bake** to save the finished textures and put them on the avatar. Then set the material's normal map UV mode back to UV0 in Poiyomi.

**Custom brushes.** Click **+** after the brush tips and pick a PNG or JPG. White (or opaque) areas paint.

**Saving and baking.** **Save** keeps your layers in an `AviCreatorEssentialsProjects` folder next to `Assets`. **Bake** writes finished PNGs to `Assets/Avi Creator Essentials Data/Baked` and can put them on your avatar using copies of your materials.

## Outline & Optimize

Open it from **Tools › Avi Creator Essentials › Outline & Optimize…**, or right-click your avatar in the Hierarchy › **Avi Creator Essentials › Add Outline To This Avatar…**, and drop your avatar in the Avatar field.

**Outline tab.** It makes a slightly bigger copy of each mesh, pushed out along smoothed normals with its faces flipped (an inverted hull), with its own material and color. The flip is part of the mesh, so the outline works whatever shader your avatar uses (Poiyomi, lilToon, Standard, VRChat Mobile…) and on Quest.

- **Look:** width in centimetres, color, and the outline shader. VRChat Mobile Toon Lit / Standard Lite work on Quest and PC. *Custom shader* and *My own outline material* are for PC. *Even width on scaled objects* (on by default) pushes the outline along the world-space normal by the exact width, so it stays the same thickness everywhere even when an object or its bones are scaled unevenly; turn it off to go back to the older width. *Expand flat silhouettes* (on by default) also grows the silhouette outward, so the outline shows on flat surfaces viewed straight on; turn it off to go back to a pure normal push.
- **What gets an outline:** tick meshes and individual material slots (expand a mesh with the arrow). Eyes, lashes, brows, mouth, cutout and transparent materials start unticked. Each mesh has its own width multiplier and optional color.
- **Keep it off areas:** add bones to leave out (for example **Add head bone**); vertices weighted to them fade out of the outline. Or paint vertex colors in Blender (red = width) and turn on *Use the mesh's vertex color*.
- **Placement:** *Separate object* adds an `…_Outline` object for each mesh, as a child of the mesh it outlines (easy to remove, and hiding the mesh hides its outline too). *Merge into the mesh* adds the outline as one more submesh of the same mesh, so there are no extra renderers, which is better for Quest.
- **Blend shapes:** the outline follows them, so it stays on the face during visemes. Shapes that barely move it are skipped. With *Link blend shapes with VRCFury* on (the default), each outline also gets a VRCFury BlendShape Link, so toggles and sliders that animate the source's blend shapes drive the outline's too. Needs VRCFury installed; without it the outline is made anyway, with a warning. Outlines made before 0.19.0 need one Generate run to get the link. The Widths tab has a **Match outline blend shapes to the originals now** button that copies the original's current slider values onto the outlines in the editor. Generate and Remove can't run in Play mode, and **Cancel** on the progress bar stops after the mesh being built.
- **Optimize:** *Weld duplicate vertices* (safe), *Simplify* (merges vertices within a few mm) and a *Triangle budget* that simplifies automatically until the outline fits. The estimate shows the outline's triangles and the avatar's Quest rank with it.
- **Run it again** to tweak: earlier outlines are replaced. **Remove outlines** takes them away; Ctrl+Z also works. Files are saved in `Assets/Avi Creator Essentials Data/Outlines/<avatar name>`.
- **Resizing outlines:** see the **Widths** tab below, or right-click one outline object, or the mesh it outlines, in the Hierarchy and pick **Resize Outline…** to change just that one. Outlines made before 0.17.0 need one Generate run first, so their width info is saved.

**Widths tab.** Lists every separate outline on the avatar, each with its own width slider. Drag a slider and the outline changes live in the scene; letting go saves it. Outlines merged into the mesh have no separate object, so they are not listed here.

**Textures tab.** Lists every texture the avatar uses, with size and memory. Cap sizes, turn on Crunch compression, mipmap streaming, turn off Read/Write, and add a Quest (Android ASTC 6x6) override, then **Apply**. Only the textures' import settings change; your image files are never edited, so you can set a size back at any time. Textures inside packages can't be changed.

## Bake Shaders for Quest

Turns a PC avatar into a Quest avatar that looks closer to the PC one. Open it from **Tools › Avi Creator Essentials › Bake Shaders for Quest…**, or right-click your avatar in the Hierarchy, and drop your avatar in the Avatar field.

For each material it renders the mesh in UV space with the real PC shader, so the baked texture holds the albedo, decals, toon shading, matcap, rim light and emission exactly as that shader draws them, for one fixed light and one fixed view direction. Emission is baked into its own texture so the Quest shader can still glow it. It then builds a Quest material (VRChat/Mobile/Toon Standard by default, or Toon Lit / Standard Lite) from the baked texture, carries the normal map through, and can duplicate the avatar as `<Avatar>_Quest` with the baked materials swapped in. Your PC avatar is never changed. Textures and materials land in `Assets/Avi Creator Essentials Data/ShaderBake/<AvatarName>/`.

**Settings:** bake resolution (512 / 1024 / 2048), Quest shader, brightness (try 0.83 if the Quest copy looks washed out on Toon Lit), bake light and ambient strength, emission on/off, edge dilation on/off, Quest copy on/off, Android ASTC 6x6 override on/off.

**Honest limits:** view-dependent effects (matcap, rim light, specular) and animated effects (hue shift, scrolling emission, AudioLink) bake frozen at their current values and will not move afterwards. The baked lighting is fixed, and the Quest shader still adds its own lighting on top, so the result is closer to the PC look, not identical. Blend shapes bake at the base pose, overlapping UVs smear, and transparent materials keep their alpha but Quest has no real transparency. The Quest copy still needs a manual pass: remove or replace Quest-rejected components (PhysBones, constraints, PC-only scripts) and switch the build target to Android before uploading.

## Mute Toggle

Show or hide objects on your avatar depending on whether you are muted in VRChat. Open it from **Tools › Avi Creator Essentials › Mute Toggle…**, or right-click your avatar in the Hierarchy.

Pick the avatar, add the objects you want to toggle (select them in the Hierarchy and press **Add selected objects**), and tick **Show when muted** and **Show when unmuted** for each one. The default is a mute indicator: the object shows while you are muted and hides while you are not.

It adds a layer called "ACE Mute Toggle" to the avatar's FX controller, driven by VRChat's built-in MuteSelf parameter. MuteSelf is sent to other players, so they see the objects change too (it can take a moment to show up for them). Nothing is added to your Expression Parameters asset and it uses none of your sync budget.

If your avatar already has a custom FX controller, the layer is added to it and nothing else changes. If it still uses VRChat's default FX layer, the tool makes a copy of the SDK sample FX controller for the avatar and uses that instead, so the default face expressions keep working. If the sample controller is not in your project, the new controller only has the mute layer, and the window will warn you about it.

Applying again replaces the previous mute setup, so you can change the objects or settings and re-apply. **Remove mute setup** takes the layer out again, and if the FX controller was made by this tool and is now empty, the avatar goes back to VRChat's default FX layer.

## Bone Posing (Scene view)

1. Select your avatar in the Hierarchy.
2. **Tools › Avi Creator Essentials › Bone Posing (Scene View)**. You can also right-click the avatar › *Avi Creator Essentials › Pose In Scene View*, or pick the tool from the Scene view's Tools overlay.
3. Click a bone, then rotate it with the handle. Switch to Move in the *Bone Posing* panel to move it instead.

To make an animation, open **Window › Animation › Animation**, select your avatar, create or pick a clip and press record. Every bone you rotate or move becomes a keyframe. Applying a saved pose while recording keys every bone it changes.

The *Bone Posing* panel also has reset bone or whole pose (back to the model's rest pose), mirror pose, humanoid-only display, bone size, and saved poses. Saved poses are shared with the painter.

Shortcuts: **Alt+R** resets the bone's rotation, **Alt+G** resets its position, and the handle follows Unity's Local/Global setting.

To stop posing, press **Exit posing** in the panel or switch to any other tool (**W**, **E**, **R**...).

If one copy of an avatar is stuck in the wrong pose, **Tools › Avi Creator Essentials › Copy Pose Between Avatars…** copies every bone's position and rotation from a source avatar in the correct pose onto the matching bones of the target avatar.

### Clothing armatures

Outfits often come with their own copy of the armature (Hoodie › Armature › Hips › ...). Posing finds these automatically and pairs their bones with the body's by name, the same way VRCFury's Armature Link does. It handles names like `Hoodie_Spine` or `Spine.001`, and outfits that skip a bone such as UpperChest. Bones that only exist on the outfit, like hoodie strings or skirt bones, stay attached to their parent and move with it.

- **Keep clothing in sync** (on by default): clothing follows the body live while you pose or scrub an animation, without changing your hierarchy. Only the body bones need keys; at upload, VRCFury merges the outfit as usual.
- **Merge into body armature…** really parents the clothing bones under the body bones, for setups that don't use VRCFury. Prefabs are unpacked first because Unity requires it. Ctrl+Z undoes the whole merge, and **Unmerge clothing** puts everything back (until Unity is restarted).

The Avatar Painter's posing uses the same matching (*Clothing follows the body* in its Pose panel), so outfits stay on while you pose for painting.

## Themes

The painter follows Unity's light or dark skin by default. Use the half-circle button in its toolbar, or Viewport › Theme, to force Dark or Light.

## Requirements

- Unity 2022.3 (VRChat's current version), Built-in Render Pipeline
- A DirectX 11 class GPU

## License

GPL-3.0. See [LICENSE.md](LICENSE.md).
