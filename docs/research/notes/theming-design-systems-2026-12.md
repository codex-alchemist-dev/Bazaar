# Design-token systems for dense professional tools (research notes, 2026-12-12)

Status: RESEARCHED. Gathered for doc 101 (UI revamp). Primary spec hosts (w3.org, m3.material.io, radix-ui.com, primer.style, linear.app) were unreachable; most claims are SECONDARY (search excerpts) and tagged as such.



Status legend: VERIFIED = primary text read; SECONDARY = search-result excerpt of a primary page or a third-party page; UNVERIFIED = not confirmed.

## Access note
Direct WebFetch to w3.org, designtokens.org, m3.material.io, radix-ui.com, primer.style, fluent2.microsoft.design and linear.app failed (host does not resolve in this session). All claims from those hosts are SECONDARY (WebSearch excerpts). Repo check: Void/Graphite/Paper theme JSON exists at src/Bazaar.Client.Theme/Themes/void.theme.json and paper.theme.json (names not yet compared to the proposed list below; read-only check not done yet).

## 1. Token architecture
- W3C Design Tokens Format Module 2025.10 is the first stable release (announced 2025-10-28). It is a W3C Community Group FINAL report, not a W3C Recommendation, and is not on the Standards Track. SECONDARY: https://www.w3.org/community/design-tokens/2025/10/28/design-tokens-specification-reaches-first-stable-version/ ; https://www.w3.org/community/reports/design-tokens/CG-FINAL-format-20251028/ ; https://www.designtokens.org/faq/
- Alias syntax: `{group.token}` inside `$value`; `{`, `}` and `.` are forbidden in token/group names. Types include color, dimension, fontFamily, fontWeight, typography, shadow. SECONDARY (third-party dev guide + search excerpt): https://camoa.github.io/dev-guides/design-systems/tailwind-tokens/w3c-design-tokens-format
- Three tiers (primitive/reference -> semantic/system -> component): common practice; SECONDARY via Fluent 2 two-layer description (global raw values, alias tokens add meaning).
- Material 3 roles: surface-container-lowest/low/default/high/highest; old elevation +1 -> Surface Container Low, +2 -> Surface Container, +3 -> Surface Container High; +4/+5 deprecated -> Surface Container Highest. Opacity overlays removed from the roles. SECONDARY: https://developer.android.com/design/ui/wear/guides/styles/color/roles-tokens ; Flutter migration https://docs.flutter.dev/release/breaking-changes/new-color-scheme-roles
- Radix 12 steps (SECONDARY, search excerpts of radix-ui.com + Flutter/Reka mirrors): 1 app background; 2 subtle background; 3 UI element background; 4-5 component default/hover-ish; 6-8 borders (Reka third-party grouping only, UNVERIFIED as Radix's own); 9 solid (highest chroma); 10 solid hover; 11 low-contrast text; 12 high-contrast text. https://www.radix-ui.com/colors/docs/palette-composition/understanding-the-scale
- Primer functional tokens (SECONDARY): `fg.*` (text/icons), `bg.*` and `border.*` each with muted/subtle and emphasis strengths; `fg.onEmphasis` pairs with emphasis backgrounds; base tokens are not mode-aware and must not be used directly in components. https://primer.style/foundations/color/overview ; https://unpkg.com/@primer/primitives@11.10.0/DESIGN_TOKENS_SPEC.md (search excerpt only)
- Fluent 2 (SECONDARY): global tokens then alias tokens named colorNeutralBackground*, colorNeutralForeground1, colorNeutralBackground5Pressed (excerpt). Exact background1-3 / stroke1 values UNVERIFIED. https://fluent2.microsoft.design/color-tokens

## 2. Elevation in dark themes
- Material 2 (SECONDARY excerpt of m2.material.io dark theme page): base #121212, elevation shown by lightening surface with a primary-colour overlay at low opacity; shadows stay dark. Overlay percentage table from memory is UNVERIFIED and not included.
- Material 3 (SECONDARY): tone-based surfaces replace tint-by-elevation; Flutter notes say surface tint is being deprecated. https://material.io/blog/tone-based-surface-color-m3 (not fetched)
- Linear (SECONDARY): LCH lets the system derive elevated surfaces, dialogs and modals from a base, not a shadow.
- Inference (not sourced): on pure #000000 a drop shadow is invisible, so OLED elevation must be tonal steps plus a hairline border.

## 3. Interaction states
- Material 3 state layers (SECONDARY): hover 8%; the user's 8/10/16 matches the M3 values seen in Flutter state.json; one Flutter revision lists focus and pressed at 0.12, another at 0.10. Which one is current is UNVERIFIED. https://flutter.googlesource.com/mirrors/flutter/+/ab928834af66c8fc64c5295d2bc622f7a331e0d7/dev/tools/gen_defaults/data/state.json
- WCAG 2.2 (SECONDARY, search excerpts of w3.org Understanding page, not fetched):
  - 2.4.13 Focus Appearance is Level AAA, not AA. Area of indicator >= 2 CSS px perimeter; 3:1 contrast between focused and unfocused states.
  - 2.4.11 Focus Not Obscured (Minimum) is Level AA. 2.4.12 Enhanced is AAA.
  - 1.4.11 Non-text Contrast (AA) 3:1 covers UI component boundaries and focus indicators. Inactive/disabled exemptions in 1.4.3/1.4.11 exist; exact wording UNVERIFIED.
- CONFLICT / correction to the brief: the brief asks for 2.4.13 as an AA requirement. It is AAA. For AA, the binding rules are 2.4.7 Focus Visible, 2.4.11 and 1.4.11. Recommend designing to 2.4.13 anyway (2px ring + 2px offset is cheap) and labelling it AAA.
- Disabled: opacity-based disabled is common practice (SECONDARY: eBay, Visa playbooks in search); prefer a dedicated token (color.text.disabled, color.border.disabled) so contrast can be checked. Inference.

## 4. Type scales for dense tools
- Material 3 type sizes (SECONDARY, Bevy port and cheatsheet): title large 22, title medium 16, title small 14, label large 14, label medium 12, label small 11, body large 16, body medium 14, body small 12. Weights: body Regular; title/label medium Medium. Tracking values only from a third-party skill page (UNVERIFIED).
- Linear: Inter Display for headings, Inter for text (SECONDARY, linear.app excerpt). Exact UI sizes: UNVERIFIED.
- VS Code 13px UI / 22px status bar / 35px tabs: UNVERIFIED (no primary source in results). A 22 default in a community extension refers to list row height, UNVERIFIED as VS Code default.
- Discord font scaling range 12-24 px (SECONDARY, Movavi guide; UNVERIFIED default 16px).
- Tabular figures: `font-variant-numeric: tabular-nums` (OpenType `tnum`), widely available, needs a font with tnum. SECONDARY: https://developer.mozilla.org/docs/Web/CSS/font-variant-numeric ; https://caniuse.com/mdn-css_properties_font-variant-numeric_tabular-nums

## 5. Dense-layout patterns
- VS Code: focusBorder is the default focus colour, used only when a component does not override it (SECONDARY, code.visualstudio.com/api/references/theme-color). list.activeSelectionBackground definition not found.
- Zed: element.background, surface.background, ghost_element_selected (Rust field; JSON key name UNVERIFIED). Schema at zed.dev/schema/themes/v0.2.0.json (not opened).
- Slack: Clean (default) vs Compact theme; Compact hides profile photos and reduces message spacing (SECONDARY, slack.com help excerpt).
- Teams: Compact chat density option (SECONDARY).
- Row heights, selection bar vs fill, unread treatment, status bar, command palette layout, which-key hints: NOT VERIFIED. No primary source read. Mark UNVERIFIED in the notes.
- Linear sidebar and density: 2024 redesign aimed at less visual noise, higher hierarchy (SECONDARY excerpt).

## 6. OKLCH palettes
- Linear: LCH-based theme generator with three inputs (base, accent, contrast) instead of 98 variables (SECONDARY). Note: a second Linear excerpt says the LCH system only covered surfaces and custom themes kept HSL; the two accounts conflict and should be read together.
- Evil Martians "OKLCH in CSS": OKLCH is readable and wide-gamut (SECONDARY excerpt; https://evilmartians.com/chronicles/oklch-in-css-why-quit-rgb-hsl).
- Gamut: browsers clip out-of-gamut colours or reduce chroma; OKLCH has no guardrail; contrast can change after gamut mapping (SECONDARY, W3C CSSWG mail excerpts https://lists.w3.org/Archives/Public/public-css-archive/2024Feb/0549.html). Mitigation: generate at build time, emit sRGB hex, then check WCAG ratios on the emitted hex.
- Inference (UNVERIFIED for Avalonia): Avalonia consumes sRGB ARGB, so OKLCH must be converted at build/generation time.
- APCA vs WCAG 2: APCA author says body text needs more contrast; body-text Lc thresholds disagree across sources (Lc 75 vs 90). APCA is not adopted in WCAG 2.2. Recommendation: WCAG 2 ratios as the AA gate; APCA only as advisory. SECONDARY: https://github.com/Myndex/SAPC-APCA/discussions/30 (author-authored).

## 7. Chat message conventions
- MUI chat: consecutive same-author messages grouped within a configurable window (SECONDARY, https://mui.com/x/react-chat/headless/examples/grouped-message-timeline/).
- Discord ~8-minute grouping: user reports only, UNVERIFIED. Discord Cozy vs Compact: Compact removes avatars and tightens spacing (SECONDARY, Discord support excerpt).
- Slack: no grouping time window found (UNVERIFIED). Clean vs Compact density SECONDARY.
- Own-message styling (bubble vs flat), date separators: NOT VERIFIED; propose flat rows with a left accent for own messages (recommendation, not sourced).

## 8. Empty states
- Atlassian (SECONDARY, https://atlassian.design/components/empty-state): an empty state appears when no data and describes what the user can do next; keep copy short.
- Primer (SECONDARY, https://primer.style/design/ui-patterns/empty-states): explain purpose for unused features and start a creation flow; errors need a specific problem and a fix/help action; avoid vague "There was a problem".
- Recommendation: purpose line + one next action + optional secondary help link.

## Recommendations for Bazaar (proposed, not decided)
Existing Void values (from the brief): background.base #000000, background.surface #0B0D12, border #262B36, text.primary #F3F5F9, text.secondary #A7AEBB, accent #A1BCFF.

Contrast checks computed by hand (sRGB relative luminance, WCAG 2 ratio; treat as hand-calculated and re-verify with a tool):
- text.primary #F3F5F9 on #000000: very high (above 15:1).
- text.secondary #A7AEBB on #000000: about 9.4:1 (passes AA).
- accent #A1BCFF on #000000: about 11.2:1; on #0B0D12: about 10.3:1.
- border #262B36 on #000000: about 1.5:1, FAILS 3:1 for control boundaries. Use only for decorative separators.
- Proposed border.strong #5A6272 on #000000: about 3.4:1 (passes 1.4.11).
- Proposed text.muted #7C8493: about 5.5:1 on #000000, 5.1:1 on #0B0D12 (passes AA).

Proposed semantic list (Void values; Graphite and Paper must be derived and gated with the same checks):
- color.surface.sunken #000000 (OLED well; also app canvas)
- color.surface.base #000000
- color.surface.raised #0B0D12 (existing background.surface)
- color.surface.overlay #11141B (menus, popovers; tonal step, no shadow reliance)
- color.surface.inverse (reserved for Paper contrast use)
- color.border.subtle #262B36 (decorative only)
- color.border.strong #5A6272 (control boundaries, inputs, focus-adjacent)
- color.text.primary #F3F5F9
- color.text.secondary #A7AEBB
- color.text.muted #7C8493 (proposed)
- color.text.disabled (dedicated token; value TBD, must be labelled exempt from 4.5:1)
- color.accent.default #A1BCFF
- color.state.hover rgba(243,245,249,0.08) over surface (M3-style 8% layer)
- color.state.pressed rgba(243,245,249,0.12)
- color.state.selected accent at about 14% fill plus a 2px accent bar (TBD; contrast to be measured)
- color.focus.ring #A1BCFF, 2px, offset 2px, visible against sunken, base and raised (2.4.13 AAA)
- color.status.* for state colour only (never decoration)
- elevation.shadow.none / .low / .high: proposed (values UNVERIFIED); on OLED rely on surface steps and border.

Conflicts to report:
1. 2.4.13 is AAA, not AA (brief implies AA).
2. Linear LCH sources disagree on rollout scope.
3. M3 focus/pressed state-layer values 0.10 vs 0.12 conflict across Flutter revisions.
4. APCA body-text thresholds conflict (Lc 75 vs 90); APCA not adopted.
5. Discord 8-minute grouping and VS Code type sizes have no primary source.

## Could not verify (list for the notes)
- All primary spec pages (W3C, M3, Radix, Primer, Fluent, Linear) were not fetched: hosts unresolved.
- VS Code default sizes, Zed JSON key names, Slack grouping window, Discord default font size, Linear exact sizes/tracking, Fluent background1-3 values, M2 elevation overlay table, M3 tracking values.
