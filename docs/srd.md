# SRD 5.2.1 source, attribution, and verification

## Source and license

The bundled rule files are from the community-maintained Markdown conversion [`downfallx/dnd-5e-srd-markdown`](https://github.com/downfallx/dnd-5e-srd-markdown), pinned to commit [`1b4b99dcb786cdd1a2fb26f8acec1551191f1ca4`](https://github.com/downfallx/dnd-5e-srd-markdown/commit/1b4b99dcb786cdd1a2fb26f8acec1551191f1ca4). All 13 Markdown source files and its `LICENSE` are included under `src/main/resources/srd/`; SHA-256 digests of the Markdown files are recorded below. The converted content is not an official Wizards of the Coast publication or an endorsement.

The authoritative English source is the [official SRD 5.2.1 page](https://www.dndbeyond.com/srd) and its [SRD 5.2.1 PDF](https://media.dndbeyond.com/compendium-images/srd/5.2/SRD_CC_v5.2.1.pdf), published May 1, 2025. The official document identifies the license as Creative Commons Attribution 4.0 International (CC BY 4.0) and requires this attribution:

> This work includes material from the System Reference Document 5.2.1 ("SRD 5.2.1") by Wizards of the Coast LLC, available at https://www.dndbeyond.com/srd. The SRD 5.2.1 is licensed under the Creative Commons Attribution 4.0 International License, available at https://creativecommons.org/licenses/by/4.0/legalcode.

This repository includes that required attribution. Changes include Markdown conversion and local indexing. The community conversion's `LICENSE` contains an older © 2024 line; it is not used as the authoritative attribution because the official PDF's required wording above is controlling. GitHub reports `NOASSERTION` for the conversion repository's machine-readable license field; the upstream `LICENSE` is retained for transparency, and the underlying SRD's official CC BY 4.0 grant is the source of the reproduced rules text.

The SRD is only the subset released for reuse, not the complete 2024 Player's Handbook, Dungeon Master's Guide, or Monster Manual. Search results cite the local Markdown filename and heading so a player can inspect the referenced material.

## Conversion check and known gaps

The conversion is pinned rather than tracked from a moving branch. Its `playing-the-game.md` **Opportunity Attacks** section was spot-checked against the corresponding section in the official PDF extracted with `pdftotext -layout`: the avoidance rule, trigger when a visible creature leaves reach, reaction attack, and timing immediately before leaving reach agree. The **Ability Checks** definition and the character-creation steps were also compared against the PDF's corresponding text. The checked official PDF SHA-256 is `8974902D109D6E63672D7C490BDE9CCF052410503D9CFA768237154FBC5E3D87`.

This was a representative spot-check, not an exhaustive line-by-line proof of the 1.9 MB conversion. PDF multi-column reading order, tables, typography, and Markdown HTML-table conversion can hide formatting or transcription differences; this remains a known provenance limitation. The local search ranks heading-sized passages by matching words and does not infer rules semantically. When no passage is found, or a ruling is ambiguous, the DM must disclose uncertainty instead of presenting an unsupported ruling as authoritative.

## Pinned Markdown file digests

Recompute with `Get-FileHash -Algorithm SHA256 src\main\resources\srd\<file>` (PowerShell) to verify vendored content.

| File | SHA-256 |
| --- | --- |
| `animals.md` | `C42082103EB868C5B8B2F6C0CBDCC8146545C149CFC7AF32524F9938EED658F9` |
| `character-creation.md` | `1C8F477398CC7CA5721542698D67147F303E4DD5A5DACDAD7CB7CEC1119F7C42` |
| `character-origins.md` | `76C92948E8E86011F3BAB326D81FAAC5EAFF9515016039CB33C3BF89E34163AF` |
| `classes.md` | `FAED31B122429262362F97CEC71C0ADA54786DC7D8C26EBFAA104D4E26325327` |
| `equipment.md` | `EEF7CB0529D933CE10983FB2C16F51CE8B7EA8044BD0B5961FBA5F472B6E9970` |
| `feats.md` | `3894F4A147DF40ADB8B090825B4C2E3E5EE2C67851ACA42305B11F2477BCFBF7` |
| `gameplay-toolbox.md` | `977FCE5F89D3DAE00C56BCF9321D6DF07A0FDE0182D7CDA3E5E71B6762891ADC` |
| `magic-items.md` | `96C71AD35DDDF0E79E47AC3D7BBE96704B5209C1F6E1BF01D543080789E18E98` |
| `monsters-A-Z.md` | `7ED4F82BC5991AC6AEEBCD894E75872C8F4CE2B13FB22FE68838DC3ECD9DDFAA` |
| `monsters.md` | `784A7E14A1F667B5C187B1FEE5EF09BF88316F7174E81B2F74D54742BAB813D3` |
| `playing-the-game.md` | `FBEF5175DA6B47B89587739240EF40260D885BC52646DD299464A4DC965E8907` |
| `rules-glossary.md` | `9B25315EF6728518F55B5B0E016D2083091F648E955A4E2AD1C1CD5D31823B2F` |
| `spells.md` | `3431F5B8F50FDB0C65CDF98F0164301C8757D20983D32B5AE9B5BE7DC634BFFB` |
