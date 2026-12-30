# Interface design

Updated: 2026-12-29

**Chosen style: Dovetail**, selected after comparing two directions in a mock-up. It is applied in `public/style.css`.

The references were taken from [Refero Styles](https://styles.refero.design/). They are used only as a visual language (colours, typography, spacing, shape), without reproducing any brand.

| File | Style | Summary |
|---|---|---|
| [style-dovetail.md](style-dovetail.md) | Dovetail | Near-black (`#0a0a0a`, cards `#141414`), white text, a single blue-violet accent (`#6798ff`). No shadows, compact density, Inter with JetBrains Mono for labels. Console-like. |
| [style-superlist.md](style-superlist.md) | Superlist | Aubergine background (`#181824`, cards `#26253b`), coral accent (`#ff4a36`). Warmer and more product-like, large headings, comfortable density. Its heading fonts are commercial; the file suggests substitutes (Inter Tight, General Sans). |

## Application notes

- The application is a working tool with tables, forms and a terminal: the palette, the components and the density matter more than large website headings.
- **States:** the reference calls for a single accent, but session states need more colours. Blue = working, green = waiting, red = failed. "Needs attention" is solid amber, and the session row is also highlighted.
- **Buttons:** the primary action is white, so that colour remains reserved for states.
- **Fonts:** Inter for text and JetBrains Mono for labels and code, served locally so that the application does not depend on the internet.
- **Terminal:** black background with Cascadia Mono. The installed JetBrains Mono covers only Latin scripts, so box-drawing characters and agent symbols would otherwise come from another font.
- `public/style.css` uses colour variables, so the palette is changed in a single place.

## Mock-up of the online platform

[mockup/index.html](mockup/index.html): navigable, with sample data, at PC and phone size. Open it in a browser. It is not production code.

**Approved by the user on 2026-12-29:**

- **Room:** illustrated, with desks and characters. One room per project of the PC. Furniture and clothes are grey and the only colour is the light of the state, so the style keeps its rule of colour for states. The pose also shows the state: typing, raised hand, resting with a mug, hands on the head, empty place in the queue. The screen of each laptop shows the role. The whiteboard on the wall opens the task board. Animations stop when the system asks for reduced motion.
- **Navigation:** Home, Room, Board, Limits and Settings; at the bottom on the phone.
- **Chat:** the work of the agent is collapsed in one line; the terminal is a second view. A permission request stays above the message box, with the exact command, where it runs and what it changes. Writing a message instead of answering refuses the request.
- **Manager:** proposes a plan with agent, model and order. Nothing starts before it is approved.
- **Board:** columns and countdown as decided in `docs/ROADMAP.md`, Phase 3. On the phone there is one column at a time, and a list on each card moves it.
- **Files:** read-only, starting with the changes.
- **Limits:** one line per PC, project and account, with the queue below and the reason of each wait.

**Decided later:** agents waiting for the user do not count for the limits (in the mock-up they do). Files are read-only in the hub, by decision of the user.
