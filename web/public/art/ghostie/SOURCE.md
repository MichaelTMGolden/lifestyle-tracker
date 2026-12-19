# Ghostie artwork: sources

Renditions of the approved handover masters (`assets/` in the Ghostie handover folder).
Basenames are kept; the suffix is the rendered width in pixels. Nothing here is read
from the handover folder at runtime. Downscaled only, never enlarged, with Lanczos.

| Master | Master SHA-256 (prefix) | Master size | Rendition | Format | Size | Rendition SHA-256 (prefix) | Used for |
|---|---|---|---|---|---|---|---|
| phone-nocturne.png | a795f7d1ba309c20 | 1774×887 | phone-nocturne-780.webp | WebP lossy q90 | 780×390 | 2a9027d87849e8cf | Prompt scene, 1x–2x at 390 px |
| | | | phone-nocturne-1170.webp | WebP lossy q90 | 1170×585 | ea720235a48df35d | Prompt scene, 3x |
| paper-quill.png | 43b6624d451c5592 | 1254×1254 | paper-quill-94.webp | WebP lossless, alpha | 94×94 | b534f0d334fd5137 | Receipt after a durable local save, 1x |
| | | | paper-quill-188.webp | WebP lossless, alpha | 188×188 | f81f20071a33501c | 2x |
| | | | paper-quill-282.webp | WebP lossless, alpha | 282×282 | ab26c873d0a73314 | 3x |
| ghostie-compact.png | b5c6d01d0bec9279 | 1254×1254 | ghostie-compact-36.webp | WebP lossless, alpha | 36×36 | 8f27420fec789c63 | Header mark beside the "Ghostie" label, 1x |
| | | | ghostie-compact-72.webp | WebP lossless, alpha | 72×72 | 94c3f1e60dc80f80 | 2x |
| | | | ghostie-compact-108.webp | WebP lossless, alpha | 108×108 | 0fe9ceb679edeb8b | 3x |
| ghostie-sigil.png | d5ced26b1217fc71 | 1254×1254 | ghostie-sigil-128.webp | WebP lossless, alpha | 128×128 | 734b784ecc24d05f | Writing home empty state (once), 1x |
| | | | ghostie-sigil-256.webp | WebP lossless, alpha | 256×256 | 5e91a5f55c15f06a | 2x |
| | | | ghostie-sigil-384.webp | WebP lossless, alpha | 384×384 | 64cea921204e55e8 | 3x |

Not shipped: ghostie-noir.png, source references, old logos, mockups and handover documents.

All artwork is decorative (`alt=""`, no pointer events); text, data and checks are HTML.
