# 100. Desktop shell: structure, vim-style navigation and design language

Status: PROPOSED (2026-12-13, owner name pending). It implements, and does not change, owner decisions already recorded in docs 27, 28, 41 (sections 4.9, 4.10, 4.12) and 93. Every rule below that cites an owner date is the owner's; the rest fills gaps under the configurability rule of 2026-10-25.
Depends on: 27-client-architecture.md, 28-windows-client.md, 29-android-client.md, 30-linux-client-and-packaging.md, 41-client-gui-customization-and-dsl.md, 41b-client-module-boundaries.md, 93-client-visual-system-and-motion.md · Used by: 45-onboarding.md (keyboard tour), 34-testing-strategy.md

## 1. Why this doc exists

The owner reviewed the shipped Linux shell (2026-12-12) and found it did not follow the client docs: no sign of the vim-style navigation, a layout unlike the one specified, and none of the recorded UX comments visible. A read-only conformance audit (project report `client-spec-audit-2026-12-13`, keys and layout parts) found the cause. The key router, the mnemonic grammar and the palette were built to the typed-command half of doc 41 section 4.12 and tested only as pure units; nothing joined them to visible UI, and the vim half (motions, leader, focus) was never built. The window is a chat card on a fixed left half and a 30-tab strip on the right, not the rail, centre and tabs layout of section 4.9. This doc states the target precisely so the build can be checked against it.

### 1.1 Conformance gaps found (desktop)
| Requirement | Source | State before this work |
|---|---|---|
| Visible mode, typed text and the "Move to: ..." overlay | 41 4.12 "Enter is always syntax" | Computed, never drawn |
| Leader `Space`, which-key after `client.hints.delay_ms`, palette on `Space Space` | 27 Keyboard and command model; 28 `windows.keys.leader` | Absent; palette opened by typing `p` then Enter, in a separate OS window, Enter ran nothing |
| `i j k l` directional keys, counts, "Vim is the reference" | 41 4.12 (owner 2026-11-12) | No motion keys; a count was rejected by the router |
| Pane and rail focus, focus ring, keyboard tab switching | 41 4.9 "Pane keyboard model"; 27 | No active-pane concept; tabs were plain buttons |
| `ngc1` first chat, `topgc` most recent chat, `unread` | 41 4.12 | Each only opened the GC pane |
| Default layout: GC rail, chat, pane tabs; 1200 px compact/wide switch | 41 4.9, 4.10 (owner 2026-11-12) | Two halves, no breakpoint |
| GC rail: DM or group, unread, last activity, agent state | 27, 28, 93 | Initials, badge, member count, unread only |
| Window status: connection chip | 27 Connection and sync | None |
| Message grouping, date separators, edited history, action chips | 27 GC message pipeline | Absent |
| Keyboard tour, key hints | 45 2.3 | Not composed in the Linux head |
| Phone: chats are the pages, chat first, theme applied | 29; 41 4.8 | Pages were pane kinds; no Bazaar theme on the phone head |

## 2. Shell structure [PROPOSED]
- **Wide (window 1200 px or more, owner 2026-11-12):** three columns. Left, the GC rail (fixed, 260 px, `layout.sidebar.width.expanded`). Centre, the active chat (a PR or code view replaces it when opened from a card, section 4.9). Right, the pane area: a tab strip over one pane at a time, sized to the remaining width (minimum 420 px). A status bar spans the bottom.
- **Compact (under 1200 px):** one column at a time, the rail, the chat or the pane area, switched by the region motions of section 3.4 and by the tab strip; the status bar stays. The width is re-evaluated on every resize; resizing never moves focus (doc 41 keyboard rule).
- **Tab strip:** each tab is an icon and a title; the strip scrolls sideways with a fade on a clipped edge and keeps the active tab in view; tabs for panes the person has not opened use the pane's default order (dashboard, board, constellation, vault, then the rest in a "more" tab list opened by `gt` with no count). The strip never clips a tab without showing that it does.
- **Status bar:** mode chip, pending keys and count, the overlay expansion ("Move to: RyuseiFuda Workday"), a key hint line (`Space` leader, `:` command, `?` help), the active region name, and the connection chip (live, connecting, offline with cache age, update required; doc 27).
- **Regions:** the focusable regions are `rail`, `chat`, `panes`. One may be active; at start none is (doc 27: nothing focused by default).
- Detaching a pane to its own window (doc 41 4.10) and dock rearranging stay OPEN, still unwired; the audit lists them.

## 3. Keyboard model [PROPOSED]
Builds on doc 27 "Keyboard and command model" (modes Normal, Insert, Palette; one root handler; pure state machine; no Ctrl chords) and doc 41 4.12 (mnemonic grammar, counts, overlay, Shift+Enter suggest). Nothing in those changes.

### 3.1 Modes
| Mode | Entered by | Left by | Keys |
|---|---|---|---|
| Normal | start; `Esc` | n/a | motions, leader, `:`, mnemonic letters |
| Insert | focusing a text input, or `i` (focuses the chat draft) | `Esc` | everything goes to the input; OS clipboard and undo keys work (`client.clipboard_in_text_inputs`) |
| Command | `:` or the first letter of a mnemonic | `Esc`, Enter | typed text; the bar shows the text and its overlay expansion; Enter runs, Shift+Enter suggests |
| Palette | `Space Space` (`client.keys.palette`) or the `palette` command | `Esc`, a pick | type to filter; `Down` and `Up` move the pick, Enter runs |

The palette opens inside the main window (a layer over the centre), focuses its query box and returns the router to Normal when it closes by any route.

### 3.2 Leader and which-key
`Space` in Normal mode is the leader (`windows.keys.leader`, default `Space`). After it, the which-key list appears once `client.hints.delay_ms` (default 500) passes, or at once on `?`; the timeout never executes anything (doc 27). Default groups: `Space g` go (chats and panes), `Space w` window regions, `Space t` theme, `Space p` or `Space Space` palette, `Space ?` key help. Groups come from the command registry (each command's mnemonic), so a module's commands show up without code here.

### 3.3 Motions (Vim is the reference, owner 2026-11-12)
Motions run only in Normal mode with an empty buffer; a leading count applies (`3j`, cap 999).
| Key | Effect |
|---|---|
| `h` / `l` | move the active region left or right (rail, chat, panes; wide and compact alike) |
| `j` / `k` | move the selection down or up inside the active region: a rail row, a chat message, a board card, a list row |
| `Enter` | open or activate the selected item; in the rail, open that chat and move to `chat` |
| `gg` / `G` | first or last item of the region; in the chat, oldest loaded or newest |
| `gt` / `gT` | next or previous tab (a count jumps to that tab: `2gt`) |
| `i` | Insert mode in the chat draft |
| `:` | Command mode (same as typing a mnemonic; the way to type one that begins with `h j k l`, for example `:kanban`) |
| `?` | which-key for the active region |
| `Esc` | clear pending keys and count, leave a mode; with nothing pending, clear the active region (back to nothing focused) |
The first motion key with no active region activates `chat`. A mnemonic whose first letter is `h j k l` needs the `:` prefix; load-time validation (doc 27) fails any mnemonic that begins with another motion or reserved key (`g`, `i`, `?`, `:`), and the remap screen refuses them.

#### 3.3.1 Constellation and Git Solar panes [PROPOSED, 2026-12-13; owner name pending]
The Constellation's Vim-style navigation is DECIDED (Bazaar.Constellation.md §1: navigating and zooming restructure the graph, a node becoming the new centre of its cluster). Doc 19 says how a key reaches the server (navigation sends a `FocusRequest`; keys are mnemonic, never Ctrl chords) and that the keyboard list mirror is required for v1 (question 3's default). This subsection says how the region motions above act when one of these panes is the tab in front and `panes` is the active region. Vim is the reference (doc 41 §4.12); nothing in §3.3 changes.
| Key | Constellation | Git Solar System |
|---|---|---|
| `j` / `k` | move the mirror selection to the next or previous row: the focused (centre) node first, then its neighbours in a stable order (kind, then title), then every other node in the same order, so the list stays the keyboard and screen-reader view of the whole graph (doc 36). Before any node is focused the mirror lists every node in that order | move to the next or previous commit in the time-ordered mirror (newest first) |
| `Enter` | focus the selected node: the pane sends a real `FocusRequest`, so the server restructures the graph around it (Reverse Gravity); the mirror is then rebuilt around the new centre | open the selected commit (`git.open-commit`) |
| `gg` / `G` | the focused (centre) node / the last row | the newest / the oldest commit |
| `+` / `-` | zoom in or out about the centre of the pane, and step the zoom tier (Far, Mid, Near) | (none) |
| `Esc` | as everywhere else: clear pending keys, then the active region | as everywhere else |
- `+` and `-` are not letters, so they never clash with a mnemonic. In Normal mode with nothing pending and `panes` active, the root key layer offers a key that no motion, reserved key or mnemonic uses to the showing pane's selectable before it reports "no command matches"; letters and digits never go to a pane this way.
- Moving back to the previous focus (and forward again) is a command with a legal mnemonic, listed in the palette and which-key, not a bare letter in Normal mode (`b` would start a mnemonic). Defaults: `starback` (back), `starforward` (forward), `starzoomin` and `starzoomout` (the same zoom as `+` and `-`). A command run while the Constellation is not showing brings it into view first.
- `ConstellationKeymap` (`f`, `b`, `n`, `p`, `+`, `-`) stays as the pane-local table. It applies when the pane control itself has keyboard focus (after a pointer click on the graph) and the root key layer left the key alone, for example in a head without the mnemonic layer.
- All of these keys and mnemonics are defaults: a person remaps them like any other (doc 41, client-wide mnemonic navigation, principle 4).
- The motion catalogue's "node swells, links ripple outward" (doc 93) belongs to the renderer and is not part of this subsection; the reduced level's "node highlight" is the mirror's accent row.

### 3.4 Region focus and the focus ring
The active region draws a 2 px accent border; the others keep the hairline border. The ring is a theme token pair (`color.accent.default` and `color.border.default`), not a literal. A layout change never moves focus (doc 41), and focus moves only by a person's key or click (doc 45).

### 3.5 Navigation commands
`ngc1` and `mgc1` select and open the first chat in the rail and move to `chat`; `topgc` opens the chat with the most recent activity; `unread` opens the first chat with unread messages (and the Dashboard when none); a count on `ngc` picks that row (`3ngc` is the third). `settings`, `constellation`, `kanban`, `ryuseifuda` open their panes in their tabs. A command whose handler is missing shows a notice in the status bar instead of failing in the log. The palette follows doc 41 principle 2 (DECIDED): it lists every command the client knows, marks the ones that cannot run here as unavailable, and choosing one shows that notice instead of running it.

### 3.6 Settings
`client.keys.palette` (key sequence, default `Space Space`, mnemonic-only, no Ctrl, validated at load), `client.hints.delay_ms` (int, default 500), `windows.keys.leader` (key, default `Space`; the Linux and Android heads read it as `client.keys.leader`), `client.compact_width_px` (int, default 1200, floor 600), `client.status_bar` (bool, default true). All install-scope rows editable by each person for their own client, no approval.

## 4. Design language [PROPOSED; extends doc 93]
The token layer, control themes, icons and fonts this language needs, and the plan that applies it, are in `101-ui-revamp-tokens-control-themes-icons.md` (PROPOSED, 2026-12-12).
The owner called the first polish pass (2026-12-13) "disappointingly mediocre": it made the screens readable and nothing more. The next pass sets a direction and applies it across the shell. The limit was the brief, not Avalonia.
- **Direction.** A calm, dense working surface for a company that runs while the owner is away: dark-first (Void), quiet neutrals, one accent, colour used for state and ownership, never decoration. The screen leads with what needs the person, then what changed, then detail.
- **Type scale** (px / weight): display 28/600 (screen titles on first-run screens), title 22/600, heading 16/600, body 14/400, label 12/600 secondary, caption 11/400 muted, mono 13 for ids and cost chips. Fonts as doc 93 (Space Grotesk headings, Inter body, JetBrains Mono).
- **Spacing:** the 4 px grid of doc 93; rows 32 px, list rows 44 px, tab strip 40 px, status bar 28 px.
- **Elevation:** three levels, tokens only: base (window), surface (pane, rail), raised (card, bubble, popup). Raised adds a hairline border one step lighter than `color.border.default` and a soft shadow on Void and Paper; nothing blurs behind long text (doc 93 materials).
- **Icons:** one set of line icons (24 grid, 1.75 stroke, round caps), drawn as geometry in the client's own icon module so no icon font or network fetch exists; icons take the text colour and the state colour. Needed: chat, dashboard, board, constellation, vault, schedule, roadmap, workday, skills, settings, search, send, attach, bell, check, alert, clock, user, agent, hash, link, lock, more.
- **Status colours:** `color.health.*` pairs (doc 93) for state pills and dots; the word always accompanies the colour. Ownership uses the hue family (doc 93): an avatar and a board card stripe take the member's hue.
- **GC rail:** header (the company name, "Chats" until the head knows it; search hint `/`), sections Pinned, Direct messages and Groups (each only when non-empty), rows with avatar (DM: the peer's avatar with its hue ring; group: a neutral hash glyph on a raised square, since doc 101 section 1.1 keeps hue for people), title (semibold while unread), last-message preview ("Name: text") or detail line, relative last activity, unread pill (the accent when it mentions you, else neutral), and an agent state dot (working, idle, waiting on you) for the chat's agent; the selected row has an accent bar and the selected fill; the active-region ring applies to the whole rail.
- **Messages:** author groups (consecutive messages by one author within `client.gc.group_window_min` share one header), date separators, a raised bubble for the person's own messages in a tinted surface and a plain surface for others, attachment cards and mention chips inside the bubble, action chips collapsed under agent messages, a composer with a placeholder of the key hints.
- **Dashboard:** a top band "Needs you" with large figures (approvals, cards in Review, unread mentions, agents in the Psych Ward) each drilling into its pane or chat; below, calmer tiles (work loop, agents and board, build health, usage) with a sparkline-free figure and a one-line label; empty states say what will appear and what the person can do now.
- **Board:** lanes with a hue stripe and a count, cards with title, assignee avatar, age ("3 h"), blocked pill and an attachment glyph; the selected card (keyboard `j`/`k`) shows the ring.
- **Empty states** always carry a purpose line and, where one exists, the next action's key (for example "Press `i` to write the first message").
- Applies to chat, dashboard, board, Skills, Vault, create-company, sign-in; the Constellation keeps its own renderer (doc 93).

## 5. Phone [PROPOSED]
Unchanged in structure (doc 29, 41 4.8, 93 "Desktop and phone split"). Findings to fix: the pages are the person's chats with chat first on the cover screen and a chat-name strip showing chat titles; the Android head merges the Bazaar theme so tokens resolve; the unfolded layout uses the chat ticker plus a pager of Diffs, Task Board and Background, with a read-only Constellation drawer (doc 29), which stays work not done in this change. This change renders the folded phone shell headless with the real theme (Void and Paper) so the owner can see it; phone gaps beyond the theme and the strip titles are listed in the report.

## 6. Testing
- Pure: key router with motions, counts, leader, `:` prefix and the reserved-key validation; command resolution for `ngc1`, `topgc`, `unread`.
- Headless against the real shell (`LinuxHead` in `tests/Bazaar.Client.ServerE2E.Tests`, `[AvaloniaFact]`): a keyboard-only walk (no pointer): `Space Space` opens the palette and Enter runs a command, `h`/`l` move the ring across rail, chat and panes, `j`/`k` move the rail selection, `ngc1` opens the first chat, `3gt` selects the third tab, `i` types into the draft and `Esc` leaves, `:kanban` opens the board; every step asserts the status bar text and the active region; screenshots at each step.
- Frames: Void and Paper at 1500x950 and a compact width of 900.

## 7. Work packages
1. Key layer: modes, leader, which-key, `:` command mode, motions and counts, region focus (`Bazaar.Client.Input`, `Bazaar.Ex`, a new `Bazaar.Client.Focus` for the region map and ring), palette in the window, nav commands.
2. Shell: three columns, 1200 px switch, tab strip with icons, status bar, connection chip (`LayoutHost`, `Linux`).
3. Icons and design tokens: icon module, elevation and type tokens (`Motion.Avalonia`, `Theme`).
4. Screens: GC rail, chat, dashboard, board, Skills, Vault, create-company, sign-in.
5. Phone: theme on the phone head, chat pages and titles, headless render.
6. Keyboard tour in the Linux head (doc 45 2.3); detach and dock; action chips and edit history (still open).

## Open questions
Answered with the recommendation; the owner can change any of these.
1. h/j/k/l-initial mnemonics need the `:` prefix. Alternative: a short timeout after the letter (rejected: a timeout that decides between a motion and a command is a surprise).
2. `j`/`k` in the chat move a message selection; scrolling by the keys is a consequence of the selection moving.
3. Compact width default 1200, as the owner said; the floor 600 matches the Posture split.
