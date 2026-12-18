---
name: Valorant Porting
description: Native Windows asset browser with violet-black surfaces and luminous red glass controls.
colors:
  accent-red: "#FF294F"
  accent-red-hover: "#FF526F"
  accent-red-pressed: "#E6415A"
  background: "#0D0C10"
  surface: "#15151B"
  surface-raised: "#1C1B22"
  surface-hover: "#26242D"
  border: "#2C2A34"
  border-hover: "#45414D"
  text: "#E4E0E7"
  text-secondary: "#C2BEC8"
  text-muted: "#9D98A5"
  on-accent: "#F5F2F5"
  success: "#3DDC97"
  warning: "#FFC24B"
typography:
  page-title:
    fontFamily: "Segoe UI"
    fontSize: "28px"
    fontWeight: 600
  empty-title:
    fontFamily: "Segoe UI"
    fontSize: "20px"
    fontWeight: 600
  preview-title:
    fontFamily: "Segoe UI"
    fontSize: "20px"
    fontWeight: 600
  body:
    fontFamily: "Segoe UI"
    fontSize: "16px"
    fontWeight: 400
  subtitle:
    fontFamily: "Segoe UI"
    fontSize: "13px"
    fontWeight: 400
  form:
    fontFamily: "Segoe UI"
    fontSize: "14px"
    fontWeight: 400
  log:
    fontFamily: "Consolas"
    fontSize: "13px"
    fontWeight: 400
rounded:
  ghost: "6px"
  focus: "20px"
  input: "10px"
  asset: "14px"
  preview: "16px"
  navigation: "21px"
  panel: "22px"
  primary: "23px"
  capsule: "24px"
spacing:
  chip-inset: "3px"
  asset-inset: "8px"
  content-inset: "12px"
  preview-inset: "20px"
  page-inset: "24px"
  panel-inset: "28px"
components:
  button-primary:
    textColor: "{colors.text}"
    typography: "{typography.body}"
    rounded: "{rounded.primary}"
    padding: "10px 20px"
  button-secondary:
    textColor: "{colors.text}"
    typography: "{typography.body}"
    rounded: "{rounded.capsule}"
    padding: "10px 18px"
  button-ghost:
    textColor: "{colors.text-secondary}"
    rounded: "{rounded.ghost}"
    padding: "4px 8px"
  navigation:
    textColor: "{colors.text}"
    rounded: "{rounded.navigation}"
    padding: "9px 16px"
    height: "40px"
  search:
    textColor: "{colors.text}"
    rounded: "{rounded.capsule}"
    height: "44px"
  input:
    backgroundColor: "{colors.surface-raised}"
    textColor: "{colors.text}"
    typography: "{typography.form}"
    rounded: "{rounded.input}"
    padding: "0px 12px"
  asset-card:
    backgroundColor: "{colors.surface}"
    rounded: "{rounded.asset}"
    padding: "10px 10px 6px 10px"
  variant-chip:
    backgroundColor: "{colors.surface}"
    rounded: "12px"
    padding: "3px"
  panel:
    backgroundColor: "{colors.surface}"
    rounded: "{rounded.panel}"
---

# Design System: Valorant Porting

## Overview

**Creative North Star: "Red Glass Armory"**

The user-approved desktop reference defines a dark, restrained Windows workspace. Violet-black planes carry fine luminous edges, translucent red selection capsules and angular ribbons. Segoe UI is explicitly required by the reference direction; native vector geometry supplies the icons, logo and atmospheric canvas.

The collection remains the dominant work surface. Use the same materials on Files, Activity, Blender, App Settings and Help, preserving the existing application capabilities. The reference is a visual direction, not evidence that every pixel or game-import path has been verified.

**Key Characteristics:**

- Violet-black tonal layers with warm white text.
- Red glass selection capsules and localized edge glow.
- Quiet native vector atmosphere behind functional content.
- Fixed global navigation, a vertical category column and a flexible collection canvas.

This system was extracted from `Theme.xaml`, `ColorOverrides.xaml`, `MainView.xaml`, `Motion.cs` and `BrandBackdrop.cs`. Review evidence in `.impeccable/review/desktop.png` and `compact.png` comes from real WPF component rendering with fixture collections using real portraits and synthetic variant swatches, rather than a live Windows screen capture. Sizes below are WPF device-independent units; `px` in portable tokens denotes the corresponding 96-DPI value.

## Colors

Near-black violet supplies the mass; saturated red marks selection, action and errors.

### Primary

- **Signal Red** (`accent-red`): selection borders, accent geometry, caret and validation borders. Theme brush hover and pressed primitives exist; custom capsule templates use their own gradient and pressed fills.
- Primary glass uses a diagonal gradient from `#64182E` to `#25151F`, edged from `#FF294F` to `#782139`. The primary pressed fill is `#64182D`; navigation presses use `#441321`.

### Neutral

- **Violet Black** (`background`): window, rail and title region.
- **Canvas Charcoal** (`surface`): collection and card ground.
- **Raised Violet** (`surface-raised`): inputs and secondary context selection; `surface-hover` supports hover feedback.
- **Graphite Edge** (`border`, `border-hover`): thin structural separations.
- **Warm White** (`text`), **Silver Violet** (`text-secondary`) and **Muted Violet** (`text-muted`): content, supporting copy and quiet metadata respectively.
- Neutral glass runs vertically from `#1B1A21` to `#100F14`; its edge runs from `#49444F` to `#2C2933`.
- AdonisUI controls retain the override dictionary's foreground `#ECE8E1`, layer border `#34313E` and hyperlink `#5AA9FF`.

### Status

- **Mint** (`success`) and **Amber** (`warning`) are reserved for semantic status. AdonisUI errors use Signal Red.

**The Local Light Rule.** Red glow belongs to selected controls, the logo and the canvas atmosphere; large ordinary reading surfaces stay dark.

## Typography

**Display / Body Fonts:** Segoe UI. **Log Font:** Consolas. The reference's native Windows typography is a confirmed user constraint. Retain normal WPF line metrics; the implementation defines no custom tracking or line-height scale.

### Hierarchy

- **Page Title** (600, 28): settings and utility page headings.
- **Empty Title** (600, 19): centered contextual collection empty-state message.
- **Preview Title** (600, 20): centered single-line selected asset name with ellipsis and full-name tooltip.
- **Body** (400, 16): navigation, toolbar and ordinary content; primary actions use 600.
- **Form** (400, 14): editable setting values.
- **Subtitle** (400, 13): supporting copy and export status.
- **Log** (400, 13): activity output in Consolas.

The brand wordmark uses Segoe UI Bold at 21. The rail carries no group captions: dividers alone separate the navigation groups, and the version moves to the wordmark tooltip.

## Layout

The main window starts at 1672 by 941 and permits a minimum of 1180 by 720. The global rail is 248 wide; its logo and three navigation groups stack in one column, separated by 1-unit dividers inset 16. The workspace begins with a 16-unit inset, sits 58 below the top, and ends 24 from the right and bottom. Its toolbar is 44 high (flexible search, then 44-unit round icon buttons for sort order and random asset, 10-unit gaps) with a 16-unit gap before the collection region.

The category selector is a vertical column 216 wide, followed by a 16-unit gutter. Its 42-high category capsules (radius 21, 18 horizontal padding, 4-unit spacing) start level with the canvas top, with no header. The flexible collection canvas clips at radius 20 over the full `BrandBackdrop` with its ribbons at the lower right. Cards wrap in `CenteredWrapPanel`; portraits use a 136-by-124 image slot, a restrained color sampled from the portrait, and a centered 13-unit name in a 28-unit row that is always shown. Overflow scrolls with a feathered lower boundary.

The right preview is 340 wide, docked inside the canvas with a 12-unit margin and the full canvas height; an open preview reserves 352 from the asset list. It is padded 20 (14 at top) with radius 16, `#1A1920` ground and `#332F3A` edge. Rows: a 40-high header with the left-aligned title and a 34-unit round close icon (`IconGhostButton`) at right; a flexible hero well (radius 14, dark radial red-violet glow) holding the portrait uniformly scaled up to 300; an optional Variants block whose swatches scroll beyond 150; for maps, the loading screen (168 high) above the minimap; the export status line with its thin progress bar; and a 48-high red outline "Send to Blender" action. Home is a distinct page (index 6), while Assets opens the collection (index 0). Settings and Help retain their vertically scrolling capped layouts.

**The Stable Rails Rule.** Preserve the fixed desktop navigation structure at supported window sizes and let the collection canvas absorb width changes.

## Elevation & Depth

Depth comes from tonal gradients, fine borders and zero-offset glow. This world deliberately uses gradients as its glass and lighting material. Avoid adding unrelated gradients or lifted shadows to ordinary content.

**Shadow Vocabulary:** Selected global navigation uses `#E92049`, blur 17, depth 0, opacity .28, applied to the background separately from crisp text. Category and card selections use borders and tint without selection shadows. The empty-state logo uses `#FF1748`, blur 45, opacity .6. Primary hover can add `#FF4655`, blur 20, opacity .35 on supported rendering tiers.

The backdrop is resolution-independent `DrawingContext` geometry. A frozen, cached 48-by-48 vector grain brush overlays radial lighting and angular ribbons. The sidebar ribbon is omitted below a height of 850 so it does not cross navigation. No shipping raster was introduced for this treatment.

## Shapes

Toolbar actions and search use pill-like radii of 22 to 24, with 1.5-unit gradient borders. Global navigation uses radius 20 at height 40; vertical categories use radius 21 at height 42. Supporting panels use radius 22 with a 1-unit border. The collection canvas clips at radius 20. Cards use radius 14; variants retain 12; forms use 10; the preview uses 16 and its hero 14. AppIcon supplies an authored duotone family on a 24-unit grid: a round 1.6 stroke plus an 18% tint of the same colour on the one surface that carries the meaning (house body, cube top, slider knobs, crosshair ring). The main shell clips at radius 16, becoming square when maximized.

## Components

**Primary Buttons — red glass actions.** `PrimaryButton` uses the selected gradient, a 1.5-unit red gradient edge, radius 23, minimum height 44 and semibold text. Default padding is 20 horizontal and 10 vertical; Send to Blender now uses the outline `AccentOutlineButton` instead. Hover strengthens the red edge and adds the motion/glow treatment. Press uses `#64182D`; disabled opacity is .4. Keyboard focus uses the shared red 2-unit outline.

**Secondary Buttons — quiet glass tools.** `SecondaryButton` uses the neutral vertical gradient and gradient edge, radius 24, minimum height 44 and padding 18 horizontal by 10 vertical. Hover edge is `#70616F`; pressed fill is `surface-hover`; disabled opacity is .4. The toolbar locally overrides widths and padding. Ghost actions use transparent radius-6 surfaces, padding 8 horizontal by 4 vertical, a hover fill of `surface-hover`, and .4 disabled opacity.

**Navigation.** Global entries are 40 high with 16 horizontal padding and 18-unit icons. Hover introduces neutral glass; selection adds red glass and a local background-only glow, identically for every entry. Home and Assets have separate selected states and destinations. Category capsules are vertical, use the same material without glow, and tint their active icon red. Both retain visible keyboard focus.

**Search and Forms — understated editable glass.** Search is 44 high with an integrated vector magnifier, placeholder and clear action. The edge becomes `#6C616E` on hover and Signal Red on keyboard focus. Forms are at least 44 high with a solid raised surface, 1-unit border and 12 horizontal padding; hover uses `border-hover`, while keyboard focus and validation errors use Signal Red. The error template is suppressed, so explanatory text belongs beside the relevant control. The templates do not define additional custom disabled search or form states.

**Asset Cards and Variant Chips.** Cards have padding 10 (6 at the bottom), uniform margin 6, radius 14, a `#18171E` ground and a 1-unit border. Hover raises the ground to `#211F28`; selection uses `#27171F` and a red edge. Variant chips keep padding 3, margin 5, radius 12 and a 2-unit border; their selected ground remains `#22191A`. Card focus follows radius 14; generic action focus follows radius 20. Empty content centers a 72-wide logo above "No Assets Found" (20, 600) and contextual recovery text: an unavailable collection points to game-folder settings, while an empty search suggests another name or clearing the search.

**Panels and Preview.** PanelCard retains a solid surface, 1-unit border and radius 22. The docked preview keeps a single-line left-aligned name, a round close icon, a bounded hero portrait and scrolling variants, with a persistent outline export action (`AccentOutlineButton`: 48 high, radius 24, `#1E1218` ground, 1.5 red edge). Loading retains the near-opaque `#F20D0C10` overlay and red loading bars; export activity shows its polite live status and thin progress bar inside the preview, just above the action, so it never covers cards; it clears when another asset is selected.

Interaction transitions use cubic ease-out: hover 160 ms, primary glow 200 ms, page reveal 180 ms, preview reveal 240 ms, category swap 140 ms and dismissal 130 ms. Navigation shifts 2 units horizontally; ordinary controls rise 2 and scale to 1.015; swatches scale to 1.04; a press normally scales to .98. Windows' client-area animation preference disables these transforms and reveals immediately. Hover state is reset when controls disable or unload.

## Do's and Don'ts

### Do:

- **Do** retain the 248-unit global rail, the vertical category column and the flexible collection canvas.
- **Do** use Signal Red (`#FF294F`) for selection, action emphasis and validation edges.
- **Do** use Segoe UI for native interface text and Consolas 13 for activity output.
- **Do** preserve native vector icons, angular ribbons and cached vector grain.
- **Do** keep Windows animation preferences and visible keyboard focus intact.

### Don't:

- **Don't** add unsupported account, news, season, map, music or cosmetic destinations.
- **Don't** replace the established red glass capsules with unrelated cards, badges or decorative gradients.
- **Don't** add captions or eyebrow labels above navigation groups or panels.
- **Don't** treat fixture renders as proof of live game loading, Blender import or exact pixel identity with the reference.
