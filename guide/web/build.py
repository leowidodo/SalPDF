#!/usr/bin/env python3
# Copyright (C) 2026 SalSoftware
# SPDX-License-Identifier: AGPL-3.0-or-later
"""Writes the guide as web pages (GitHub Pages) from the same text, pictures and practice documents as the application.

    python guide/web/build.py [folder]        # default: artifacts/guide-site

Only the Python standard library. The pages load nothing from other sites.
"""
import html
import json
import re
import shutil
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from urllib.parse import quote

sys.stdout.reconfigure(encoding="utf-8")
GUIDE = Path(__file__).resolve().parent.parent
RESOURCES = GUIDE.parent / "src/SalPDF.UI/Resources"
SITE = "https://leowidodo.github.io/SalPDF/"
SOURCE = "https://github.com/leowidodo/SalPDF"
STORE = "https://apps.microsoft.com/detail/9P0ZZR8ZTCX1"  # the first choice on Windows; guide.js points the button there
LANGUAGES = {"id": "Indonesia", "en": "English"}
# What only the web pages say; everything else is in the content or in the application's own resources.
WORDS = {
    "id": {"lang": "Bahasa", "get": "Unduh SalPDF", "store": "Microsoft Store (disarankan)", "installer": "installer dari GitHub", "others": "macOS dan Linux", "all": "Semua panduan", "step": "Langkah", "sample": "Unduh dokumen contoh", "free": "Fitur Pro, gratis di SalPDF",
           "foot": "SalPDF gratis dan open source (AGPL-3.0). Dokumen di gambar adalah contoh buatan. Situs ini tidak memakai pelacak."},
    "en": {"lang": "Language", "get": "Download SalPDF", "store": "Microsoft Store (recommended)", "installer": "installer from GitHub", "others": "macOS and Linux", "all": "All guides", "step": "Step", "sample": "Download the practice document", "free": "Pro features, free in SalPDF",
           "foot": "SalPDF is free and open source (AGPL-3.0). The documents in the pictures are made up. This site has no trackers."},
}
# The step whose picture stands for the guide in the list; otherwise the second one.
COVERS = {"windows": 2, "to-word": 2, "to-excel": 2, "organize": 2}
MOUSE = '<svg viewBox="0 0 20 31" style="left:{x:.2f}%;top:{y:.2f}%" aria-hidden="true"><path d="M0,0V26L6.5,20L11,30.5L16,28.4L11.5,18.2H20Z" fill="#000" stroke="#fff" stroke-width="1.6"/></svg>'


def strings(language):
    def read(name):
        return {d.get("name"): d.findtext("value") for d in ET.parse(RESOURCES / name).getroot().iter("data")}
    return read("Strings.resx") | (read(f"Strings.{language}.resx") if language != "en" else {})


def label(text):
    """As GuideBook.Label: without the dots of a menu item and its access key."""
    text = re.sub(r"\(_\w\)", "", text).replace("_", "")
    return " ".join(text.split()).rstrip("….: ")


class Book:
    def __init__(self, language):
        self.language = language
        self.words = WORDS[language]
        self.strings = strings(language)
        self.content = json.loads((GUIDE / "content" / f"{language}.json").read_text(encoding="utf-8"))
        self.guides = self.content["guides"]
        self.by_id = {g["id"]: g for g in self.guides}

    def rich(self, text):
        text = html.escape(text, quote=False)
        text = re.sub(r"\{(\w+)\}", lambda m: f"<b>{html.escape(label(self.strings[m[1]]), quote=False)}</b>", text)
        return re.sub(r"`([^`]+)`", r"<kbd>\1</kbd>", text)

    def plain(self, text):
        return re.sub(r"\{(\w+)\}", lambda m: label(self.strings[m[1]]), text).replace("`", "")

    def words_of(self, guide):
        return html.escape(self.plain(" ".join([guide["title"], guide["problem"], guide["search"], *guide["steps"], *guide["notes"]])))


def film(book, guide):
    """The film with its times, as SalPDF.UI.Guide.GuideFilm.Load gives them."""
    data = json.loads((GUIDE / "images" / book.language / f"{guide['id']}.json").read_text(encoding="utf-8"))
    assert len(data["steps"]) == len(guide["steps"]), f"{book.language}/{guide['id']}: one picture for each step"
    frames, steps, now = [], [], 0.0
    for step, text in enumerate(guide["steps"]):
        steps.append(round(now, 3))
        start, mine = now, [f for f in data["frames"] if f[0] == step]
        for i, f in enumerate(mine):
            length = f[1] / 1000 + (0.9 if i == 0 else 0)
            if i == len(mine) - 1:
                length += max(0, 1.2 + len(book.plain(text)) * 0.045 - (now + length - start))
            frames.append([step, round(now, 3), round(length, 3), f[2], f[3], f[4], *(f[5:8] if len(f) > 5 else [None, 0, 0])])
            now += length
    return data, {"w": data["w"], "h": data["h"], "folder": f"../../images/{book.language}/{guide['id']}/", "frames": frames, "steps": steps, "length": round(now + 2.5, 3)}


def frame(book, path, up, title, about, body):
    """path: the page without its language, such as 'print/'; up: the way to the root of the site."""
    others = "".join(
        f'<span aria-current="true">{name}</span>' if code == book.language else f'<a href="{up}{code}/{path}" hreflang="{code}" lang="{code}">{name}</a>'
        for code, name in LANGUAGES.items())
    links = "".join(f'<link rel="alternate" hreflang="{code}" href="{SITE}{code}/{path}">' for code in LANGUAGES)
    return f"""<!DOCTYPE html>
<html lang="{book.language}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>{html.escape(title)}</title>
<meta name="description" content="{html.escape(about)}">
<link rel="canonical" href="{SITE}{book.language}/{path}">{links}
<link rel="icon" href="{up}logo.svg" type="image/svg+xml">
<link rel="stylesheet" href="{up}style.css">
</head>
<body>
<header class="top"><div>
<a class="brand" href="{up}{book.language}/"><img src="{up}logo.svg" alt="">{html.escape(book.content["title"])}</a>
<nav class="lang" aria-label="{book.words["lang"]}">{others}</nav>
<a class="button" href="{SOURCE}/releases/latest" data-windows="{STORE}">{book.words["get"]}</a>
</div></header>
<main>
{body}
</main>
<footer><div><p><b>{book.words["get"]}</b> · Windows: <a href="{STORE}">{book.words["store"]}</a>, <a href="{SOURCE}/releases/latest">{book.words["installer"]}</a> · {book.words["others"]}: <a href="{SOURCE}/releases/latest">GitHub</a></p>
<p>{book.words["foot"]} <a href="{SOURCE}">GitHub</a></p></div></footer>
<script src="{up}guide.js"></script>
</body>
</html>
"""


def index(book):
    chapters = []
    for chapter, title in book.content["chapters"].items():
        cards = []
        for g in (g for g in book.guides if g["chapter"] == chapter):
            still = json.loads((GUIDE / "images" / book.language / f"{g['id']}.json").read_text(encoding="utf-8"))
            picture = still["steps"][COVERS.get(g["id"], 1)]["i"]
            cards.append(f'<a class="card" href="{g["id"]}/" data-s="{book.words_of(g)}"><img src="../images/{book.language}/{g["id"]}/{picture}" '
                         f'width="{still["w"]}" height="{still["h"]}" alt="" loading="lazy"><b>{html.escape(g["title"])}</b><span>{book.rich(g["problem"])}</span></a>')
        chapters.append(f'<section class="chapter"><h2>{html.escape(title)}</h2><div class="cards">{"".join(cards)}</div></section>')
    search = html.escape(book.strings["GuideSearch"])
    body = f"""<h1>{book.words["free"]}</h1>
<p class="lead">{html.escape(book.content["intro"])}</p>
<div class="find"><input type="search" placeholder="{search}" aria-label="{search}"></div>
<p class="none" role="status" hidden>{html.escape(book.strings["GuideNoMatch"])}</p>
{"".join(chapters)}"""
    return frame(book, "", "../", book.content["title"], book.content["intro"], body)


def page(book, guide):
    data, played = film(book, guide)
    side = "".join(
        f"<h3>{html.escape(title)}</h3>" + "".join(
            f'<a href="../{g["id"]}/"{" aria-current=" + chr(34) + "page" + chr(34) if g is guide else ""}>{html.escape(g["title"])}</a>'
            for g in book.guides if g["chapter"] == chapter)
        for chapter, title in book.content["chapters"].items())
    steps = []
    for i, (text, still) in enumerate(zip(guide["steps"], data["steps"])):
        w, h = data["w"], data["h"]
        marks = "".join(f'<i style="left:{(x - 5) / w * 100:.2f}%;top:{(y - 5) / h * 100:.2f}%;width:{(mw + 10) / w * 100:.2f}%;height:{(mh + 10) / h * 100:.2f}%"></i>'
                        for x, y, mw, mh in still["m"])
        mouse = MOUSE.format(x=still["x"] / w * 100, y=still["y"] / h * 100) if still["x"] >= 0 else ""
        steps.append(f'<li class="step"><p><span class="n">{i + 1}</span><span>{book.rich(text)}</span></p><div class="shot">'
                     f'<img src="{played["folder"]}{still["i"]}" width="{w}" height="{h}" loading="lazy" alt="{html.escape(book.words["step"])} {i + 1}: {html.escape(book.plain(text))}">{marks}{mouse}</div></li>')
    dots = "".join(f'<button type="button" aria-label="{book.words["step"]} {i + 1}">{i + 1}</button>' for i in range(len(steps)))
    names = [book.content["samples"][s] for s in guide["sample"].split()]
    samples = "".join(f'<a class="button" href="../../samples/{book.language}/{quote(n)}" download>{book.words["sample"]}{" (" + html.escape(n) + ")" if len(names) > 1 else ""}</a>' for n in names)
    related = "".join(f'<li><a href="../{r}/">{html.escape(book.by_id[r]["title"])}</a></li>' for r in guide["related"])
    body = f"""<div class="page">
<nav class="side" aria-label="{book.words["all"]}"><details open><summary>{book.words["all"]}</summary>{side}</details></nav>
<article>
<h1>{html.escape(guide["title"])}</h1>
<p class="lead">{book.rich(guide["problem"])}</p>
<div class="film"><img src="{played["folder"]}{played["frames"][0][6]}" width="{data["w"]}" height="{data["h"]}" alt="">
<div class="bar" hidden><button type="button" class="play" data-play="{html.escape(book.strings["GuidePlay"])}" data-pause="{html.escape(book.strings["GuidePause"])}"></button><p></p><div class="dots">{dots}</div></div></div>
{f'<div class="try">{samples}</div>' if samples else ""}
<ol class="steps">{"".join(steps)}</ol>
<section class="notes"><h2>{html.escape(book.strings["GuideNotes"])}</h2><ul>{"".join(f"<li>{book.rich(n)}</li>" for n in guide["notes"])}</ul></section>
<section class="related"><h2>{html.escape(book.strings["GuideRelated"])}</h2><ul>{related}</ul></section>
<script type="application/json" id="film">{json.dumps(played, separators=(",", ":"))}</script>
</article></div>"""
    return frame(book, f"{guide['id']}/", "../../", f"{guide['title']} - SalPDF", book.plain(guide["problem"]), body)


def main():
    out = Path(sys.argv[1] if len(sys.argv) > 1 else GUIDE.parent / "artifacts/guide-site")
    if out.exists():
        if any(out.iterdir()) and not (out / "guide.js").exists():
            sys.exit(f"{out} is not a guide site: nothing written.")
        shutil.rmtree(out)
    out.mkdir(parents=True)
    for name in ("style.css", "guide.js", "logo.svg"):
        shutil.copy(GUIDE / "web" / name, out)
    (out / ".nojekyll").touch()
    shutil.copytree(GUIDE / "images", out / "images", ignore=shutil.ignore_patterns("*.json"))
    count = 0
    for language in LANGUAGES:
        shutil.copytree(GUIDE / "samples" / language, out / "samples" / language)
        book = Book(language)
        (out / language).mkdir()
        (out / language / "index.html").write_text(index(book), encoding="utf-8", newline="\n")
        for guide in book.guides:
            (out / language / guide["id"]).mkdir()
            (out / language / guide["id"] / "index.html").write_text(page(book, guide), encoding="utf-8", newline="\n")
            count += 1
    # The start page goes to the language of the browser: Indonesian, otherwise English.
    (out / "index.html").write_text(f"""<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>SalPDF</title>
<link rel="icon" href="logo.svg" type="image/svg+xml"><link rel="stylesheet" href="style.css">
<script>location.replace(/^(id|in)\\b/i.test(navigator.language) ? 'id/' : 'en/')</script></head>
<body><main><h1>SalPDF</h1><p><a href="id/" lang="id">Panduan (Indonesia)</a></p><p><a href="en/">Guide (English)</a></p></main></body></html>
""", encoding="utf-8", newline="\n")
    pages = [out / "index.html", *out.glob("*/index.html"), *out.glob("*/*/index.html")]
    for file in pages:
        text = file.read_text(encoding="utf-8")
        for link in re.findall(r'(?:href|src)="([^"#:]+)"', text):
            target = file.parent / html.unescape(link).replace("%20", " ")
            assert (target / "index.html").is_file() if link.endswith("/") else target.is_file(), f"{file.relative_to(out)}: {link}"
    size = sum(f.stat().st_size for f in out.rglob("*") if f.is_file())
    print(f"{count} guides, {len(pages)} pages, {size / 1e6:.1f} MB in {out}")


if __name__ == "__main__":
    main()
