"""
Renders samples/policies/src/*.md into PDFs in samples/policies/.

The PDFs use real typographic hierarchy (title / section headings / tables / page numbers) so that
Document Intelligence's layout model recovers the structure, just like it would for a real HR handbook.

Usage:  python scripts/make_sample_pdfs.py
Needs:  pip install reportlab
"""
from __future__ import annotations

import pathlib
import re

from reportlab.lib import colors
from reportlab.lib.enums import TA_LEFT
from reportlab.lib.pagesizes import A4
from reportlab.lib.styles import ParagraphStyle, getSampleStyleSheet
from reportlab.lib.units import mm
from reportlab.platypus import ListFlowable, ListItem, Paragraph, SimpleDocTemplate, Spacer, Table, TableStyle

ROOT = pathlib.Path(__file__).resolve().parent.parent
SRC = ROOT / "samples" / "policies" / "src"
OUT = ROOT / "samples" / "policies"

styles = getSampleStyleSheet()
TITLE = ParagraphStyle("PolicyTitle", parent=styles["Title"], fontSize=20, leading=24, alignment=TA_LEFT, spaceAfter=6)
META = ParagraphStyle("Meta", parent=styles["Normal"], fontSize=8.5, textColor=colors.HexColor("#555555"), spaceAfter=14)
H2 = ParagraphStyle("H2", parent=styles["Heading2"], fontSize=13.5, leading=17, spaceBefore=12, spaceAfter=6)
BODY = ParagraphStyle("Body", parent=styles["BodyText"], fontSize=10.5, leading=14.5, spaceAfter=7)
CELL = ParagraphStyle("Cell", parent=BODY, spaceAfter=0)


def inline(text: str) -> str:
    text = text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
    return re.sub(r"\*\*(.+?)\*\*", r"<b>\1</b>", text)


def footer(canvas, doc, title: str) -> None:
    canvas.saveState()
    canvas.setFont("Helvetica", 8)
    canvas.setFillColor(colors.HexColor("#777777"))
    canvas.drawString(20 * mm, 12 * mm, f"Northwind Labs · {title} · Internal")
    canvas.drawRightString(A4[0] - 20 * mm, 12 * mm, f"Page {doc.page}")
    canvas.restoreState()


def render(md_path: pathlib.Path) -> pathlib.Path:
    lines = md_path.read_text(encoding="utf-8").splitlines()
    story, paragraph, table_rows = [], [], []
    title = md_path.stem

    def flush_paragraph():
        if paragraph:
            story.append(Paragraph(inline(" ".join(paragraph)), BODY))
            paragraph.clear()

    def flush_table():
        if not table_rows:
            return
        data = [[Paragraph(inline(c), CELL) for c in row] for row in table_rows]
        table = Table(data, colWidths=[95 * mm, 60 * mm], hAlign="LEFT")
        table.setStyle(TableStyle([
            ("BACKGROUND", (0, 0), (-1, 0), colors.HexColor("#E8EEF7")),
            ("GRID", (0, 0), (-1, -1), 0.5, colors.HexColor("#A0A8B5")),
            ("VALIGN", (0, 0), (-1, -1), "TOP"),
            ("TOPPADDING", (0, 0), (-1, -1), 4),
            ("BOTTOMPADDING", (0, 0), (-1, -1), 4),
        ]))
        story.extend([table, Spacer(1, 8)])
        table_rows.clear()

    bullets: list[str] = []

    def flush_bullets():
        if bullets:
            story.append(ListFlowable([ListItem(Paragraph(inline(b), BODY)) for b in bullets], bulletType="bullet"))
            bullets.clear()

    for i, line in enumerate(lines):
        stripped = line.strip()
        if stripped.startswith("|"):
            flush_paragraph(); flush_bullets()
            cells = [c.strip() for c in stripped.strip("|").split("|")]
            if not all(set(c) <= {"-", " ", ":"} for c in cells):
                table_rows.append(cells)
            continue
        flush_table()

        if stripped.startswith("# "):
            flush_paragraph(); flush_bullets()
            title = stripped[2:]
            story.append(Paragraph(inline(title), TITLE))
            # The line right after the title is the metadata line.
            if i + 2 < len(lines) and lines[i + 2].startswith("Northwind Labs"):
                story.append(Paragraph(inline(lines[i + 2]), META))
        elif stripped.startswith("Northwind Labs ·"):
            continue  # already rendered as META
        elif stripped.startswith("## "):
            flush_paragraph(); flush_bullets()
            story.append(Paragraph(inline(stripped[3:]), H2))
        elif stripped.startswith("- "):
            flush_paragraph()
            bullets.append(stripped[2:])
        elif not stripped:
            flush_paragraph(); flush_bullets()
        else:
            paragraph.append(stripped)

    flush_paragraph(); flush_bullets(); flush_table()

    out = OUT / f"{md_path.stem}.pdf"
    doc = SimpleDocTemplate(str(out), pagesize=A4, leftMargin=20 * mm, rightMargin=20 * mm,
                            topMargin=20 * mm, bottomMargin=22 * mm, title=title, author="Northwind Labs (fictional)")
    doc.build(story, onFirstPage=lambda c, d: footer(c, d, title), onLaterPages=lambda c, d: footer(c, d, title))
    return out


if __name__ == "__main__":
    for md in sorted(SRC.glob("*.md")):
        print("rendered", render(md).relative_to(ROOT))
