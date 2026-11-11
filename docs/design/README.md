# Interface design

Updated: 2026-11-11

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
