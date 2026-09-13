#!/usr/bin/env python3
"""Convert a Markdown document in this repository into a formatted Word file.

Written rather than installed because the alternative - Pandoc - is a separate
program someone has to have, while this runs for anyone with the repository and
Python. It handles the subset of Markdown these documents actually use: headings,
paragraphs, bullet and numbered lists, tables, fenced code blocks, blockquote
callouts, horizontal rules, and inline bold, italic and code.

It is not a general Markdown engine and does not try to be. Anything outside that
subset is written through as plain text rather than silently dropped, so a
mistake shows up in the output instead of disappearing from it.

Usage: md-to-docx.py <input.md> <output.docx> ["Document Title"]
"""

import re
import sys

from docx import Document
from docx.enum.table import WD_TABLE_ALIGNMENT
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Inches, Pt, RGBColor

# Muted and printable. A document read on screen and on paper should not depend on
# colour to be legible, so these carry emphasis rather than meaning.
INK = RGBColor(0x1A, 0x1A, 0x1A)
GREY = RGBColor(0x55, 0x55, 0x55)
ACCENT = RGBColor(0x1F, 0x4E, 0x79)
CODE_INK = RGBColor(0xA3, 0x15, 0x15)

HEADING_SIZES = {1: 20, 2: 15, 3: 12.5, 4: 11}


def shade(cell, hex_colour):
    """Fill a table cell. python-docx has no API for this, so it is set in the XML."""
    element = OxmlElement("w:shd")
    element.set(qn("w:val"), "clear")
    element.set(qn("w:fill"), hex_colour)
    cell._tc.get_or_add_tcPr().append(element)


def left_bar(paragraph, hex_colour="1F4E79"):
    """A vertical rule down the left of a paragraph, used for callouts."""
    borders = OxmlElement("w:pBdr")
    left = OxmlElement("w:left")
    left.set(qn("w:val"), "single")
    left.set(qn("w:sz"), "18")
    left.set(qn("w:space"), "8")
    left.set(qn("w:color"), hex_colour)
    borders.append(left)
    paragraph._p.get_or_add_pPr().append(borders)


def add_inline(paragraph, text, base_size=10.5, base_colour=INK):
    """Render bold, italic and code spans inside one line of text."""
    pattern = r"(\*\*[^*]+\*\*|(?<!\*)\*[^*]+\*(?!\*)|`[^`]+`)"

    for part in re.split(pattern, text):
        if not part:
            continue

        run = paragraph.add_run()
        run.font.size = Pt(base_size)
        run.font.color.rgb = base_colour

        if part.startswith("**") and part.endswith("**"):
            run.text = part[2:-2]
            run.bold = True
        elif part.startswith("`") and part.endswith("`"):
            run.text = part[1:-1]
            run.font.name = "Consolas"
            run.font.size = Pt(base_size - 1)
            run.font.color.rgb = CODE_INK
        elif part.startswith("*") and part.endswith("*"):
            run.text = part[1:-1]
            run.italic = True
        else:
            # A link becomes "text (target)". A Word reader cannot follow a relative
            # repository path, and hiding it would lose information the reader needs
            # to find the file themselves.
            run.text = re.sub(r"\[([^\]]+)\]\(([^)]+)\)", r"\1 (\2)", part)


def add_code_block(document, lines):
    table = document.add_table(rows=1, cols=1)
    table.alignment = WD_TABLE_ALIGNMENT.LEFT
    cell = table.cell(0, 0)
    shade(cell, "F4F4F4")
    cell.paragraphs[0].text = ""

    for index, line in enumerate(lines):
        paragraph = cell.paragraphs[0] if index == 0 else cell.add_paragraph()
        paragraph.paragraph_format.space_after = Pt(0)
        paragraph.paragraph_format.space_before = Pt(0)

        run = paragraph.add_run(line if line else " ")
        run.font.name = "Consolas"
        run.font.size = Pt(8.5)
        run.font.color.rgb = RGBColor(0x24, 0x29, 0x2E)

    document.add_paragraph().paragraph_format.space_after = Pt(4)


def add_table(document, rows):
    header = rows[0]
    body = rows[1:]

    table = document.add_table(rows=1, cols=len(header))
    table.style = "Table Grid"
    table.alignment = WD_TABLE_ALIGNMENT.LEFT

    for index, text in enumerate(header):
        cell = table.rows[0].cells[index]
        shade(cell, "1F4E79")
        cell.paragraphs[0].text = ""
        run = cell.paragraphs[0].add_run(re.sub(r"\*+|`", "", text))
        run.bold = True
        run.font.size = Pt(9.5)
        run.font.color.rgb = RGBColor(0xFF, 0xFF, 0xFF)

    for row_index, row in enumerate(body):
        cells = table.add_row().cells

        for index, text in enumerate(row[: len(header)]):
            # Banding, so a wide row stays readable across the page.
            if row_index % 2 == 1:
                shade(cells[index], "F7F9FB")

            cells[index].paragraphs[0].text = ""
            add_inline(cells[index].paragraphs[0], text, base_size=9.5)

    document.add_paragraph().paragraph_format.space_after = Pt(4)


def split_row(line):
    return [cell.strip() for cell in line.strip().strip("|").split("|")]


def convert(source, destination, title):
    document = Document()

    style = document.styles["Normal"]
    style.font.name = "Segoe UI"
    style.font.size = Pt(10.5)
    style.paragraph_format.space_after = Pt(7)
    style.paragraph_format.line_spacing = 1.15

    for section in document.sections:
        section.left_margin = Inches(0.9)
        section.right_margin = Inches(0.9)
        section.top_margin = Inches(0.8)
        section.bottom_margin = Inches(0.8)

    lines = open(source, encoding="utf-8").read().splitlines()
    index = 0
    wrote_title = False

    while index < len(lines):
        line = lines[index]
        stripped = line.strip()

        if stripped.startswith("```"):
            index += 1
            block = []

            while index < len(lines) and not lines[index].strip().startswith("```"):
                block.append(lines[index])
                index += 1

            add_code_block(document, block)
            index += 1
            continue

        is_table = (
            stripped.startswith("|")
            and index + 1 < len(lines)
            and re.match(r"^\|[\s:|-]+\|$", lines[index + 1].strip())
        )

        if is_table:
            rows = [split_row(stripped)]
            index += 2

            while index < len(lines) and lines[index].strip().startswith("|"):
                rows.append(split_row(lines[index].strip()))
                index += 1

            add_table(document, rows)
            continue

        if stripped.startswith(">"):
            block = []

            while index < len(lines) and lines[index].strip().startswith(">"):
                block.append(lines[index].strip().lstrip(">").strip())
                index += 1

            paragraph = document.add_paragraph()
            paragraph.paragraph_format.left_indent = Inches(0.2)
            paragraph.paragraph_format.space_before = Pt(6)
            paragraph.paragraph_format.space_after = Pt(10)
            left_bar(paragraph)
            add_inline(
                paragraph,
                " ".join(part for part in block if part),
                base_size=10,
                base_colour=GREY,
            )
            continue

        heading = re.match(r"^(#{1,4})\s+(.*)$", stripped)

        if heading:
            level = len(heading.group(1))
            # Every emphasis marker goes, single asterisks included. A heading is
            # already styled, so "*verified*" would print its own asterisks.
            text = re.sub(r"\*+|`", "", heading.group(2))

            if level == 1 and not wrote_title:
                paragraph = document.add_paragraph()
                run = paragraph.add_run(text)
                run.bold = True
                run.font.size = Pt(24)
                run.font.color.rgb = ACCENT
                paragraph.paragraph_format.space_after = Pt(2)
                wrote_title = True
            else:
                paragraph = document.add_heading(level=min(level, 4))
                paragraph.text = ""
                run = paragraph.add_run(text)
                run.bold = True
                run.font.size = Pt(HEADING_SIZES[level])
                run.font.color.rgb = ACCENT if level <= 2 else INK
                paragraph.paragraph_format.space_before = Pt(14 if level <= 2 else 10)
                paragraph.paragraph_format.space_after = Pt(5)

            index += 1
            continue

        if stripped in {"---", "***", "___"}:
            # A thin spacer rather than a drawn line: a page full of rules reads as noise.
            document.add_paragraph().paragraph_format.space_after = Pt(2)
            index += 1
            continue

        bullet = re.match(r"^[-*]\s+(.*)$", stripped)
        numbered = re.match(r"^(\d+)\.\s+(.*)$", stripped)

        if bullet or numbered:
            paragraph = document.add_paragraph(
                style="List Bullet" if bullet else "List Number")
            paragraph.paragraph_format.space_after = Pt(3)
            add_inline(paragraph, bullet.group(1) if bullet else numbered.group(2))
            index += 1
            continue

        if not stripped:
            index += 1
            continue

        add_inline(document.add_paragraph(), stripped)
        index += 1

    document.core_properties.title = title
    document.save(destination)
    return destination


if __name__ == "__main__":
    if len(sys.argv) < 3:
        print(__doc__)
        sys.exit(1)

    title = sys.argv[3] if len(sys.argv) > 3 else ""
    print("Wrote " + convert(sys.argv[1], sys.argv[2], title))
