---
version: 1
slug: "app-valorantporting-views-controls-studio-xaml"
primary_target: "app/ValorantPorting/Views/Controls/Studio.xaml"
related_targets: []
---

Scope: 3D inspector page (Studio control). Mode: Operate. Audience: people checking an asset before sending it to Blender. Job: confirm it is the right model with the right textures, at a glance. Constraints: established tactical world (square TacticalFrame controls, Bahnschrift caps labels, #FF4655 accent, dark slate surfaces); nothing floats over the 3D view; French and English strings.

## Direction contract
THESIS: The model owns the page; every control lives on a rail around it, never on top of it. Refuses the category default of floating overlay toolbars and a dump of dropdowns.
OWN-WORLD: Slate stage framed by two hairline rails (toolbar above, status below) in Surface; square segmented controls with the red selected edge; texture thumbnails as square tiles that light red when chosen.
STORY: The user sees the model immediately, switches Textured/Solid/Wireframe from one segmented control, scans the texture tiles on the right, opens one to read its channels, and closes or goes back.
FIRST VIEWPORT: Title and Close on top; stage takes all width minus a 312 px panel; toolbar 48 px above the stage (render mode left, light/background/recenter/compare/capture icons right); status 36 px below (mouse hints left, vertex and triangle counts right).
FORM: viewer with framing rails and side inspector, position 4 of 7; seed: cfced19048946410 (dealt structures declined by the user's brief: "sobre, simple à lire et à utiliser, pas de gros élément qui empêche la vue").
FINISH: "unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance"
