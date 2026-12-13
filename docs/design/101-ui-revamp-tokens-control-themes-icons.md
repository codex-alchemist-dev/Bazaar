# 101. UI revamp: semantic tokens, control themes, icons and fonts

Status: PROPOSED (2026-12-12, owner name pending). The owner asked for a UX/UI revamp of the client after judging the first polish pass "disappointingly mediocre" (doc 100 section 4). This doc adds the foundation that the doc 100 design language needs and plans how it is applied. It changes no DECIDED item. Every value below is a Rubedo-overridable token (doc 93 "Everything is a Rubedo-overridable token") under the configurability rule of 2026-10-25.
Depends on: 27-client-architecture.md, 41-client-gui-customization-and-dsl.md, 93-client-visual-system-and-motion.md, 100-desktop-shell-navigation-and-design-language.md · Research: `docs/research/notes/avalonia-12-theming-2026-12.md`, `docs/research/notes/theming-design-systems-2026-12.md`

## 1. Why the first pass looked mediocre
A read-only audit of the client (2026-12-12) found causes below the screens:
| Finding | Effect |
|---|---|
| The theme had 85 tokens and no semantic layer. There was no raised or overlay surface, no strong border, no muted text, no hover, pressed or selected state, no focus ring, no elevation and no type ramp beyond body and small. | Every screen improvised. Elevation and states were missing or literal. |
| Void's only border (`#262B36`) is about 1.5:1 on black. | Control edges failed WCAG 1.4.11 (3:1 for UI component boundaries). |
| `Avalonia.Themes.Fluent` is loaded, but none of its resource keys were mapped to Bazaar tokens. | Every stock Button, TextBox, ListBox, TabItem, ScrollBar, ToolTip and ComboBox rendered as grey Fluent defaults. Only buttons a view built through `ThemeVisuals.Primary` looked like Bazaar. |
| Only the Linux head installed the `Bazaar.*` resource dictionary (`LinuxTheme.Build`, a copy of the unused `AvaloniaThemeGenerator`). | On Windows and Android, token lookups resolved to nothing. |
| There were three unrelated dark palettes: Void, `BuiltIn/dark.theme.json` and `Views/BuiltInThemes.cs`. | Fallback paths showed a different product. |
| Doc 93 says the fonts are bundled. None were: the theme only named Inter and JetBrains Mono, and the OS supplied whatever it had. | Type looked different on every machine. |
| 53 client view files used literal colours, and the literal scan (`ViewLiteralScanTests`) covered only 2 projects. | Theme switches left islands of the wrong colour. |
| There was no icon set. | Tabs, the rail and actions were text only. |

## 1.1 Design direction [PROPOSED]
These rules sharpen doc 100 section 4 where the first pass fell back on generic defaults. The owner's fixed inputs stay unchanged: Void, one accent, the shared hue family, the three typefaces and WCAG 2.2 AA.
- **Colour belongs to people; the accent belongs to you.**
  - Every member, agent or human, has a hue from the golden-angle family (`HueFamily`), the same hue as their Constellation star.
  - That hue appears in four places only: the avatar ring, a 2 px stroke down the left of their message group, the stripe on their board cards, and their name where a sentence names them as the actor.
  - The accent marks the person's own focus, selection and primary action. Everything else is neutral.
  - This is the one bold element. Everything around it stays quiet.
- **Sentences over metrics.**
  - The dashboard leads with a decision queue: one row per item waiting on the person, written as a sentence with the actor's name in their hue and the key that acts on it ("Charles asks you to approve the staging deploy").
  - Counts are small figures beside section headings, not big-number tiles.
  - Calmer sections follow: work loop, agents and board, build health, usage.
- **Hierarchy decides shape.**
  - Radius 6 on controls, 10 on raised cards, 0 on panes (flush to the window), full on avatars and pills. An agent's avatar is a rounded square instead, its one quiet mark (`ThemeVisuals.Avatar`).
  - No card sits inside another card. No shadow on Void.
- **Plain copy.**
  - Sentence case everywhere. No all-caps labels: the mode chip reads "Normal", not "NORMAL".
  - No meta strings joined with middle dots. Metadata gets its own position and colour.
  - No arrows appended to button text.
  - Relative times in words ("3 min", "yesterday").
  - Errors say what happened and what to do. Empty states give a purpose line and the next action's key.
- **Machine values in mono only:** ids, hashes, costs and key sequences (doc 93). Never labels.
- **Motion:** one orchestrated moment. When the window opens after an absence, the decision queue settles in, once and quickly (the desktop subtle level). Nothing else moves at rest. Hover and press feedback stays at 80 ms and has no travel.
- **Reading measure:** message and document text is capped at about 72 characters per line. Wide panes add margin, not line length.

## 2. Token layer: theme schemaVersion 3 [PROPOSED]
Version 3 is additive: every v1 and v2 token keeps its name and meaning. `ThemeDefaults` migrates v1 and v2 files by deriving the new tokens from the old ones, so imported themes keep working. The validator accepts versions 1 to 4, always writes the current version (4, which adds only the phone type tokens of section 6.1), and still rejects unknown tokens. Resource keys keep the doc 27 convention: `Bazaar.<token>` holds the Color, Double or FontFamily, and `Bazaar.brush.<token>` holds the brush.

| Group | Tokens | Rule |
|---|---|---|
| Surfaces | `color.surface.sunken`, `color.surface.raised`, `color.surface.overlay` (with the existing `color.background.base` and `color.background.surface`) | Elevation is tonal: each level is one step lighter on dark themes and whiter on Paper. Void stays pure black at base, because a shadow on black is invisible. |
| Borders | `color.border.subtle` (decorative hairline), `color.border.strong` (control boundaries, inputs) | `border.strong` is at least 3:1 on `background.surface`. `border.default` stays for separators. |
| Text | `color.text.muted` (captions), `color.text.disabled`, `color.text.danger`, `color.text.on.accent` | `muted` is at least 4.5:1 on base, surface and raised. `on.accent` is at least 4.5:1 on the accent. `disabled` is exempt (WCAG 1.4.3 excludes inactive components). |
| Accent | `color.accent.hover`, `color.accent.pressed`, `color.accent.subtle` (selection fill) | Primary text stays at least 4.5:1 on `accent.subtle`. |
| States | `color.state.hover`, `color.state.pressed`, `color.state.selected` | Opaque per theme (not alpha layers), so contrast is checkable. Primary text is at least 4.5:1 on each. |
| Focus | `color.focus.ring`, `focus.ring.width` (2), `focus.ring.offset` (2) | The ring is at least 3:1 on base and surface. 2 px with a 2 px offset also meets WCAG 2.2 2.4.13 (AAA), which costs nothing extra. |
| Elevation | `elevation.raised.{y,blur,opacity}`, `elevation.overlay.{y,blur,opacity}` | Soft shadow on Graphite and Paper. Effectively none on Void, where the tonal step and the hairline carry elevation. |
| Type | `font.family.heading` (Space Grotesk); `font.size.caption` 11, `label` 12, `heading` 16, `title` 22, `display` 28, `mono` 13 | The doc 100 section 4 ramp. Body 14 and small 12 stay. |
| Spacing, shape | `space.xl` 24, `space.xxl` 32, `radius.lg` 14 | Completes the doc 93 4 px grid (4, 8, 12, 16, 24, 32). |
| Layout | `layout.row.height` 32, `layout.listrow.height` 44, `layout.tabstrip.height` 40, `layout.statusbar.height` 28 | The doc 100 section 4 spacing rules. |

The fallback palettes (`BuiltIn/dark.theme.json` and the Views `bazaar-dark`) carry the Void values, so every path shows one product.

**Surface levels.** Doc 100 section 4's three elevation levels map onto five surfaces:
- base (window);
- surface (pane, rail);
- raised (card, bubble).

The two new ones sit on either side of that ladder. Sunken is a well inside a surface (input, code block). Overlay is a popup, palette or sheet.

**Hairlines.** A raised card's hairline uses `color.border.default`. `color.border.subtle` is for separators inside a surface, and `color.border.strong` is for control boundaries. On dark themes subtle is darker than default.

## 3. Control themes and one theme applier [PROPOSED]
- A new module `Bazaar.Client.Theme.Avalonia` holds `ThemeApplier`. It builds one resource dictionary from the generator, so the generator is the single source and the Linux copy goes. It swaps the dictionary in live, sets the Avalonia theme variant (Dark for Void and Graphite, Light for Paper) and installs token-driven styles. Every head (Linux, Windows, Android) uses it at start and on a live switch.
- **Fluent mapping.** The applier writes the Fluent resource keys from tokens into the same dictionary, so a theme switch recolours stock controls with no view restart. Key names are checked against the Avalonia 12.2.1 Fluent source: `SystemAccentColor` and its steps, `ButtonBackground*`, `TextControl*`, the list highlight brushes, ScrollBar, ToolTip, ComboBox, CheckBox and ToggleSwitch keys, and `ControlCornerRadius`/`OverlayCornerRadius` from `radius.sm`/`radius.md`.
- **Styles.**
  - Keyboard focus draws the `color.focus.ring` ring. Fluent itself styles only `:focus`; the applier limits the ring to keyboard focus.
  - Scrollbars are thin overlays.
  - Hover and pressed fills come from the state tokens. A selected list row takes `state.selected` with a 3 px accent bar.
  - Inputs take a `border.strong` edge that turns accent on focus.
  - Default buttons are quiet (raised surface, subtle border). The `primary` style class fills with the accent.
  - Tool tips sit on the overlay surface.
  - Brush transitions use `motion.duration.hover` and are none when `reducedMotion` is on.
- A view never needs a per-control colour again. A view that sets one anyway uses a token, and the widened literal scan (section 6) fails the build on a literal.

## 4. Icons [PROPOSED]
- A new module `Bazaar.Client.Icons` (UI-neutral) holds an `IconKind` enum and path data on a 24 grid. `Bazaar.Client.Icons.Avalonia` renders it as `BazaarIcon`: stroked, 1.75 at 24 px scaled with size, round caps and joins, no fill, cached geometry.
- The geometry is original, so no third-party icon geometry enters the AGPL repo. No icon font or network fetch exists (doc 100 section 4).
- The set: the doc 100 list (chat, dashboard, board, constellation, vault, schedule, roadmap, workday, skills, settings, search, send, attach, bell, check, alert, clock, user, agent, hash, link, lock, more) plus the controls the screens need (chevrons, plus, close, git branch, pull request, terminal, code, approval, inbox, archive, star, filter, AI suggestion, keyboard, status dot, edit, delete, external link, refresh, sidebar, right panel, command).
- Icons take the text colour or a state colour. Every meaningful icon carries an accessible name; decorative ones are hidden from assistive tech.

## 5. Fonts [PROPOSED]
Inter (UI and body), Space Grotesk (headings) and JetBrains Mono (code, ids, cost chips) are bundled as embedded resources in a client font module. All three are SIL OFL 1.1 (OSI-approved), credited in `NOTICE`, and come from the families' own GitHub releases. Only the weights the type ramp uses ship. The bundled Space Grotesk build has no 600 weight, so headings use 500 (heading 16) and 700 (title 22, display 28) instead of doc 100's 600. Heads register the bundled fonts at start. A theme family name the bundle doesn't hold passes through to the OS, so imported themes still work. This makes doc 93's "bundled" true.

## 6. Applying it [PROPOSED]
The screens follow doc 100 sections 2 to 4: the three-column shell and status bar, the key model with region focus ring and in-window palette, and the rail, messages, dashboard, board, first-run, Skills, Vault and Settings. Rules added here:
- **Shared building blocks.** `ThemeVisuals` (doc 93 package 7) grows the doc 100 type ramp (display, title, heading, label, caption), a raised card, a list row, a state pill (word plus colour), and an empty state built from a purpose line and the next action's key. Screens use these instead of local styling.
- **Literal scan.** `ViewLiteralScanTests` widens from 2 projects to every `src/Bazaar.Client.*.Avalonia` project. The allowlist holds the theme sources and the terminal ANSI palette, which is its own token family (doc 55). The 53 files with literals move to tokens. Diff add and remove colours use the health pairs.
- **In-window notices.** Status notices become an in-window sheet over the main window instead of a separate OS window (doc 93 desktop motion: dialog fade and 6 px drop).
- **Windows first-run.** The Windows first-run screen must survive `ShellVisuals.Install`. The audit found it is replaced there.

## 6.1 Phone [PROPOSED]
The phone keeps its own structure and behaviour (doc 29; doc 93 "Desktop and phone split"; doc 100 section 5). This doc changes only how the phone reads tokens. It brings no desktop structure, key model, focus ring, hover state or desktop density to the phone.
- **Applier profile.** The Android head installs the same token dictionary, theme variant and Fluent mapping as the desktop heads (section 3). It does not install the desktop-only styles: hover fills, the keyboard focus ring and the 32 px row and control heights. Pressed fills stay. `ThemeApplier` takes the profile as an argument; desktop is the default.
- **Phone type scale.** Doc 93 sets body 15/22 on the phone, small 12, and headings 22 and 18. The theme schema carries these as phone tokens next to the desktop ramp (schemaVersion 4; v1 to v3 files gain the defaults on migration): `font.size.phone.body` 15, `font.size.phone.small` 12, `font.size.phone.heading` 18 and `font.size.phone.title` 22, with line heights `font.lineheight.phone.body` 22. Phone views read only the phone tokens. The desktop ramp (section 2) is unchanged.
- **Targets.** Every phone control meets doc 93's 48 dp minimum. A headless test checks the phone views.
- **Translucency.** Doc 93's materials rule holds: the top strip, the radial and sheets are translucent, tinted from tokens over what lies behind. Message lists stay opaque. Reduced transparency makes them opaque.
- **Token names.** The `Bazaar.Strip.*`, `Bazaar.Coach.*` and `Bazaar.Accent` keys doc 93 names are installed as aliases of the shared semantic tokens. Phone code binds those keys, so doc 93 stays true and a theme still needs only one set of values.

## 7. Testing
- **Pure:** the v3 validator (new contrast pairs, version 1 to 3 migration, unknown-token rejection), icon catalogue completeness and path grammar, key router and region map (doc 100 section 6).
- **Headless:**
  - Every Fluent key the applier maps resolves.
  - A live theme switch recolours an existing control.
  - Every theme resolves the v3 tokens.
  - Bundled fonts resolve from the embedded collection, not from fallback.
  - The focus ring follows the active region.
- **Frames:** swatch boards, a control gallery, the icon sheet, a type specimen, and each revamped screen in Void, Graphite and Paper at 1500×950 and a compact width of 900, saved as PNGs through `BAZAAR_SCREENSHOT_DIR` (the non-blank check stays). No pixel goldens yet (doc 34).

## 8. Work packages
Built as one change in two waves:
- **Foundations:** A1 tokens, A2 control themes and applier, A3 icons, A4 key router, A5 region focus, A6 fonts.
- **Application:** B1 shell and status bar, B2 key wiring and palette, B3 rail, B4 chat, B5 dashboard, B6 board, B7 first-run, B8 Skills, Vault and Settings, B9 and B10 literal sweeps, B11 Windows and Android theme application and phone strip titles, B12 building blocks and in-window notices.

## Open questions
Answered with the recommendation; the owner can change any of these.
1. **States as opaque colours or alpha layers?** Opaque per theme. Contrast stays checkable, and Avalonia composes them without blending surprises over translucent chrome.
2. **Shadows on Void?** No. Use tonal steps plus a hairline. Shadows are invisible on pure black.
3. **Ship variable or static fonts?** Static, only the weights the ramp uses, to keep the client small.
4. **APCA?** Advisory only. WCAG 2 ratios stay the gate (doc 93 says WCAG 2.2 AA). APCA is not part of WCAG 2.2.
