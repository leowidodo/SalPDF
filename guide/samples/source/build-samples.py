# Copyright (C) 2026 SalSoftware
# SPDX-License-Identifier: AGPL-3.0-or-later
"""Makes the practice documents of the guide (guide/samples/<language>) with an installed Chrome or Edge.

    python guide/samples/source/build-samples.py <chrome.exe> <folder with Inter-*.ttf>

Everything in them is invented. The finished files are in the repository; run this only to change them.
Needs Pillow, numpy (the scan) and cryptography (the signature, made with a throw-away test certificate).
"""
import datetime, io, pathlib, subprocess, sys, tempfile

HERE = pathlib.Path(__file__).resolve().parent
OUT = HERE.parent
CHROME, FONTS = sys.argv[1], pathlib.Path(sys.argv[2]).resolve()

T = {
    "id": dict(
        festival="Festival Kopi<br>Nusantara", date="Minggu, 14 Maret 2027",
        lead="Dua puluh kedai kopi dari seluruh Indonesia berkumpul di satu taman, dengan kelas menyeduh, musik akustik, dan pasar biji kopi.",
        foot="Festival Kopi Nusantara · dokumen contoh", about="Tentang acara",
        about1="Festival ini mempertemukan petani, penyangrai, dan penikmat kopi. Pengunjung bisa mencicipi kopi dari dua belas daerah dan belajar menyeduh langsung dari ahlinya.",
        about2="Acara terbuka untuk umum dan tidak dipungut biaya masuk. Panitia menyiapkan air minum, tempat duduk, dan jalur untuk kursi roda.",
        goals="Tujuan", g=["Mengenalkan kopi dari dua belas daerah", "Membuka pasar baru untuk petani kecil", "Mengajak 3.000 pengunjung dalam satu hari"],
        schedule="Jadwal acara", s=["Pintu dibuka", "Kelas menyeduh", "Lomba barista", "Musik akustik", "Pasar biji kopi"],
        budget="Anggaran", bh=["Kebutuhan", "Jumlah", "Harga satuan", "Total"],
        b=[["Sewa taman", "1", "6.000.000", "6.000.000"], ["Tenda", "12", "450.000", "5.400.000"], ["Meja dan kursi", "80", "35.000", "2.800.000"], ["Panggung dan suara", "1", "4.500.000", "4.500.000"], ["Poster", "200", "9.000", "1.800.000"]],
        total=["Total", "", "", "20.500.000"], contact="Kontak panitia: Rani, 0800-000-000", map="Denah lokasi", stage="Panggung",
        sponsor="Sponsor", thanks="Terima kasih atas dukungannya", pack="Paket sponsor",
        p=[("Emas", "Logo di panggung utama dan poster"), ("Perak", "Logo di pintu masuk dan meja"), ("Perunggu", "Logo di situs acara")],
        price="Daftar harga", priceh=["Kode", "Nama barang", "Kemasan", "Stok", "Harga"],
        items=["Biji kopi Gayo", "Biji kopi Toraja", "Biji kopi Kintamani", "Biji kopi Flores", "Teko leher angsa", "Kertas saring", "Gilingan tangan", "Timbangan digital", "Cangkir keramik", "Botol cold brew"], unit=["250 g", "1 buah", "100 lembar"], branch=["Gudang utama", "Toko Senja"],
        receipt="KUITANSI", rows=[("Nomor", "KW-0148"), ("Tanggal", "12 Januari 2027"), ("Diterima dari", "Kedai Kopi Senja"), ("Untuk", "Sewa tenda dan meja")], rh=["Uraian", "Jumlah", "Total"],
        r=[["Sewa tenda", "4", "1.800.000"], ["Sewa meja", "10", "750.000"]], rt=["Total", "", "2.550.000"], rnote="Pembayaran diterima dengan lunas.",
        contract="Surat persetujuan", c=["Yang bertanda tangan di bawah ini menyetujui penyelenggaraan Festival Kopi Nusantara pada 14 Maret 2027 di Taman Kota.", "Panitia bertanggung jawab atas kebersihan, keamanan, dan izin acara. Dokumen ini hanya contoh dan tidak memiliki kekuatan hukum."],
        signed="Ditandatangani secara digital", signer="Contoh Penanda Tangan", reason="Disetujui", place="Jakarta",
        names=dict(proposal="Proposal Festival", sponsor="Sponsor", prices="Daftar Harga", scan="Kuitansi Scan", signed="Surat Bertanda Tangan")),
    "en": dict(
        festival="Riverside<br>Coffee Festival", date="Sunday, 14 March 2027",
        lead="Twenty coffee makers from all over the country meet in one park, with brewing classes, acoustic music and a market for beans.",
        foot="Riverside Coffee Festival · sample document", about="About the event",
        about1="The festival brings growers, roasters and coffee lovers together. Visitors taste coffee from twelve regions and learn to brew it from the people who do it best.",
        about2="Everyone is welcome and there is no entrance fee. We provide drinking water, places to sit and a path for wheelchairs.",
        goals="Goals", g=["Show coffee from twelve regions", "Open a new market for small growers", "Welcome 3,000 visitors in one day"],
        schedule="Schedule", s=["Doors open", "Brewing class", "Barista contest", "Acoustic music", "Bean market"],
        budget="Budget", bh=["Item", "Quantity", "Unit price", "Total"],
        b=[["Park rental", "1", "600.00", "600.00"], ["Tents", "12", "45.00", "540.00"], ["Tables and chairs", "80", "3.50", "280.00"], ["Stage and sound", "1", "450.00", "450.00"], ["Posters", "200", "0.90", "180.00"]],
        total=["Total", "", "", "2,050.00"], contact="Contact: Rani, 0800 000 000", map="Site map", stage="Stage",
        sponsor="Sponsors", thanks="Thank you for your support", pack="Sponsor packages",
        p=[("Gold", "Logo on the main stage and posters"), ("Silver", "Logo at the entrance and tables"), ("Bronze", "Logo on the website")],
        price="Price list", priceh=["Code", "Product", "Pack", "Stock", "Price"],
        items=["Gayo beans", "Toraja beans", "Kintamani beans", "Flores beans", "Gooseneck kettle", "Paper filters", "Hand grinder", "Digital scale", "Ceramic cup", "Cold brew bottle"], unit=["250 g", "1 piece", "100 sheets"], branch=["Main warehouse", "Riverside shop"],
        receipt="RECEIPT", rows=[("Number", "RC-0148"), ("Date", "12 January 2027"), ("Received from", "Riverside Coffee"), ("For", "Rental of tents and tables")], rh=["Description", "Quantity", "Total"],
        r=[["Tent rental", "4", "180.00"], ["Table rental", "10", "75.00"]], rt=["Total", "", "255.00"], rnote="Paid in full.",
        contract="Letter of approval", c=["The undersigned approves the Riverside Coffee Festival on 14 March 2027 in the City Park.", "The organisers are responsible for cleaning, safety and permits. This document is only a sample and has no legal force."],
        signed="Digitally signed", signer="Sample Signer", reason="Approved", place="Jakarta",
        names=dict(proposal="Festival Proposal", sponsor="Sponsors", prices="Price List", scan="Scanned Receipt", signed="Signed Letter")),
}

STYLE = "".join(f"@font-face{{font-family:G;font-weight:{w};src:url('{(FONTS / n).as_uri()}')}}" for w, n in ((400, "Inter-Regular.ttf"), (700, "Inter-Bold.ttf"))) + """
@page{size:A4;margin:0}*{box-sizing:border-box;margin:0;padding:0}
body{font-family:G;color:#1d2b28;-webkit-print-color-adjust:exact;print-color-adjust:exact}
.p{width:210mm;height:296.9mm;position:relative;overflow:hidden;break-after:page;padding:22mm 20mm}.p:last-child{break-after:auto}
h1{font-size:42pt;line-height:1.1;letter-spacing:-1pt}h2{font-size:28pt;margin-bottom:9mm}h3{font-size:16pt;margin:8mm 0 4mm}
p,li{font-size:13pt;line-height:1.55}li{margin:0 0 2mm 6mm}.foot{position:absolute;left:20mm;bottom:12mm;font-size:9pt;color:#6b7976}
table{border-collapse:collapse;width:100%;font-size:12pt}td,th{border:1px solid #9fb0ab;padding:3mm;text-align:left}th{background:#dcebe4}
td.n,th.n{text-align:right}.sum td{background:#fbf1e2;font-weight:700}
.j{display:flex;gap:12mm;align-items:center;height:34mm;border-top:1px solid #45618c;font-size:19pt}.j b{font-size:26pt;color:#ffd166;width:34mm}
"""
ART = """<svg viewBox="0 0 210 128" style="position:absolute;left:0;top:0;width:210mm;height:128mm;background:#17463b"><circle cx="150" cy="58" r="44" fill="#e8803a"/><circle cx="150" cy="58" r="33" fill="#f6e7d2"/><circle cx="150" cy="58" r="27" fill="#5b3420"/><path d="M150 38c10 8 10 16 0 20s-10 12 0 20c-13-4-17-12-12-19s14-11 12-21z" fill="#e9c9a0"/><path d="M0 104c40-20 70 14 110-2s60-16 100 0v26H0z" fill="#1f5a4c"/><path d="M0 116c44-14 80 8 120-2s60-8 90 0v14H0z" fill="#e8803a"/></svg>"""
PARK = """<svg viewBox="0 0 170 70" style="width:170mm;height:70mm;margin-bottom:8mm"><rect width="170" height="70" rx="4" fill="#f6e7d2"/><circle cx="132" cy="20" r="11" fill="#e8803a"/><path d="M0 50c30-24 54-14 82-4s60 2 88-12v32a4 4 0 0 1-4 4H4a4 4 0 0 1-4-4z" fill="#1f5a4c"/><g fill="#fff"><path d="M24 50l12-14 12 14z"/><path d="M58 54l12-14 12 14z"/><path d="M94 52l12-14 12 14z"/></g><g fill="#c4591b"><rect x="28" y="50" width="16" height="10"/><rect x="62" y="54" width="16" height="10"/><rect x="98" y="52" width="16" height="10"/></g></svg>"""


def table(head, rows, last=None, numbers=(1, 2, 3)):
    cell = lambda t, i, v: f"<{t}{' class=n' if i in numbers else ''}>{v}</{t}>"
    line = lambda t, r, c="": f"<tr{c}>" + "".join(cell(t, i, v) for i, v in enumerate(r)) + "</tr>"
    return "<table>" + line("th", head) + "".join(line("td", r) for r in rows) + (line("td", last, " class=sum") if last else "") + "</table>"


def page(body, style=""):
    return f"<div class=p style='{style}'>{body}</div>"


def pdf(title, pages, out, lang):
    with tempfile.TemporaryDirectory(dir=HERE.parents[2] / "artifacts") as tmp:
        source = pathlib.Path(tmp) / "a.html"
        source.write_text(f"<!doctype html><html lang={lang}><meta charset=utf-8><title>{title}</title><style>{STYLE}</style><body>{''.join(pages)}</body></html>", "utf-8")
        subprocess.run([CHROME, "--headless=new", "--disable-gpu", f"--user-data-dir={tmp}/c", "--no-pdf-header-footer", f"--print-to-pdf={out}", source.as_uri()], check=True, capture_output=True)


def proposal(t):
    foot = f"<div class=foot>{t['foot']}</div>"
    return [
        page(f"{ART}<h1 style='position:absolute;left:20mm;top:142mm'>{t['festival']}</h1><p style='position:absolute;left:20mm;top:182mm;font-size:22pt;font-weight:700;color:#c4591b'>{t['date']}</p><p style='position:absolute;left:20mm;top:201mm;width:160mm;font-size:15pt'>{t['lead']}</p>{foot}"),
        page(f"<h2>{t['about']}</h2>{PARK}<p>{t['about1']}</p><p style='margin-top:5mm'>{t['about2']}</p><h3>{t['goals']}</h3><ul>{''.join(f'<li>{g}</li>' for g in t['g'])}</ul>{foot}"),
        page(f"<h2>{t['budget']}</h2>{table(t['bh'], t['b'], t['total'])}<p style='margin-top:9mm'>{t['contact']}</p>{foot}"),
        page(f"<h2>{t['map']}</h2><svg viewBox='0 0 170 200' style='width:170mm;height:200mm'><rect width='170' height='200' rx='6' fill='#bfe0cf'/><path d='M0 120c50-20 100 30 170-6v26c-60 30-120-14-170 8z' fill='#7cc0dc'/><g fill='#fff'><rect x='16' y='18' width='38' height='26' rx='3'/><rect x='64' y='18' width='38' height='26' rx='3'/><rect x='112' y='18' width='38' height='26' rx='3'/><rect x='16' y='58' width='38' height='26' rx='3'/><rect x='112' y='58' width='38' height='26' rx='3'/></g><circle cx='83' cy='71' r='14' fill='#e8803a'/><rect x='50' y='162' width='70' height='24' rx='4' fill='#17463b'/><text x='85' y='177' fill='#fff' font-size='8' text-anchor='middle'>{t['stage']}</text></svg>", "background:#eef6f2"),
        page(f"<h2>{t['schedule']}</h2>" + "".join(f"<div class=j><b>{h}</b>{s}</div>" for h, s in zip(("08.00", "09.00", "11.00", "14.00", "17.00"), t["s"])), "background:#1d3557;color:#fff"),
    ]


def sponsor(t):
    colours = ("#c28a00", "#77828d", "#a65a2a")
    return [
        page(f"<h1 style='margin-top:150mm'>{t['sponsor']}</h1><p style='margin-top:6mm;font-size:17pt'>{t['thanks']}</p>", "background:#5b2a86;color:#fff"),
        page(f"<h2>{t['pack']}</h2>" + "".join(f"<div style='background:{c};color:#fff;border-radius:5mm;padding:9mm;height:58mm;margin-bottom:8mm'><h3 style='margin:0 0 3mm;font-size:22pt'>{n}</h3><p>{d}</p></div>" for c, (n, d) in zip(colours, t["p"])), "background:#fff1c9"),
    ]


def prices(t, lang):
    def rows(k):
        for i, name in enumerate(t["items"] * 2):
            price = 45 + 13 * ((i * 7 + k * 5) % 17)
            yield [f"K{k}{i + 1:02}", name, t["unit"][0 if i % 10 < 4 else 2 if i % 10 == 5 else 1], str(6 + (i * 11 + k) % 90), ("1.250.000" if i % 10 == 6 else f"{price}.000") if lang == "id" else "125.00" if i % 10 == 6 else f"{price / 10:.2f}"]
    return [page(f"<h2 style='margin-bottom:3mm'>{t['price']}</h2><p style='margin-bottom:6mm'>{b}</p>{table(t['priceh'], rows(k + 1), numbers=(3, 4)).replace('<table>', '<table style=font-size:11pt>')}") for k, b in enumerate(t["branch"])]


def receipt(t):
    rows = "".join(f"<p style='font-size:15pt'><span style='display:inline-block;width:46mm'>{a}</span>: {b}</p>" for a, b in t["rows"])
    stamp = "<svg viewBox='0 0 100 60' style='position:absolute;right:26mm;top:176mm;width:58mm'><g fill='none' stroke='#2b4fa8'><rect x='3' y='3' width='94' height='40' rx='6' stroke-width='3'/><path d='M12 34c10-30 14-26 12-6s8-18 14-14 0 16 8 10 10-14 14-8 6 12 26 2' stroke-width='2.4'/></g></svg>"
    return page(f"<h1 style='letter-spacing:0;font-size:34pt;margin-bottom:10mm'>{t['receipt']}</h1>{rows}<div style='height:10mm'></div>{table(t['rh'], t['r'], t['rt'], numbers=(1, 2)).replace('<table>', '<table style=font-size:15pt>')}<p style='margin-top:10mm;font-size:15pt'>{t['rnote']}</p>{stamp}").replace("background:#17463b;color:#fff", "")


def scan(t, out, lang):
    """The receipt as a scanner gives it: a slightly turned, grey, grainy picture without any text."""
    import numpy as np
    from PIL import Image, ImageFilter
    with tempfile.TemporaryDirectory(dir=HERE.parents[2] / "artifacts") as tmp:
        source, shot = pathlib.Path(tmp) / "a.html", pathlib.Path(tmp) / "a.png"
        source.write_text(f"<!doctype html><html lang={lang}><meta charset=utf-8><style>{STYLE} th{{background:#e9e9e9!important;color:#111!important}} td{{border-color:#333}}</style><body>{receipt(t)}</body></html>", "utf-8")
        subprocess.run([CHROME, "--headless=new", "--disable-gpu", f"--user-data-dir={tmp}/c", "--hide-scrollbars", "--force-device-scale-factor=2.0833", "--window-size=794,1123", f"--screenshot={shot}", source.as_uri()], check=True, capture_output=True)
        page_image = Image.open(shot).convert("RGB")
    turned = page_image.rotate(0.7, Image.BICUBIC, fillcolor=(255, 255, 255)).filter(ImageFilter.GaussianBlur(0.7))
    pixels = np.asarray(turned).astype(float)
    noise = np.random.default_rng(7).normal(0, 3.0, pixels.shape[:2])
    shade = np.linspace(0.93, 0.99, pixels.shape[1])[None, :]
    pixels = pixels * np.stack([shade, shade * 0.995, shade * 0.965], -1) + noise[..., None]
    Image.fromarray(pixels.clip(0, 255).astype("uint8")).save(out, "PDF", resolution=200, quality=62, title=t["names"]["scan"])


def sign(path, t):
    """Adds a signature field and an adbe.pkcs7.detached signature in an incremental update."""
    import re
    from cryptography import x509
    from cryptography.hazmat.primitives import hashes, serialization
    from cryptography.hazmat.primitives.asymmetric import rsa
    from cryptography.hazmat.primitives.serialization import pkcs7
    data = path.read_bytes()
    size, root, start = (int(re.findall(p, data)[-1]) for p in (rb"/Size (\d+)", rb"/Root (\d+) 0 R", rb"startxref\s+(\d+)"))
    obj = lambda n: re.search(rb"(?:^|\n)" + str(n).encode() + rb" 0 obj\s*(.*?)\s*endobj", data, re.S)[1]
    first = next(int(m[1]) for m in re.finditer(rb"(?:^|\n)(\d+) 0 obj\s*<<\s*/Type /Page\b(?!s)", data))
    room, text = 8192, lambda s: b"(" + s.encode("latin-1") + b")"
    new = {
        root: obj(root).rstrip()[:-2] + b"\n/AcroForm <</Fields [%d 0 R] /SigFlags 3>>>>" % size,
        first: obj(first).rstrip()[:-2] + b"\n/Annots [%d 0 R]>>" % size,
        size: b"<</Type /Annot /Subtype /Widget /FT /Sig /T (Signature) /V %d 0 R /Rect [0 0 0 0] /F 132 /P %d 0 R>>" % (size + 1, first),
        size + 1: b"<</Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /Name " + text(t["signer"]) + b" /Reason " + text(t["reason"]) + b" /Location " + text(t["place"]) + b" /M (D:20270112090000+07'00') /ByteRange [0 0000000000 0000000000 0000000000] /Contents <" + b"0" * room * 2 + b">>>",
    }
    out, at = bytearray(data if data.endswith(b"\n") else data + b"\n"), {}
    for n, body in new.items():
        at[n] = len(out)
        out += b"%d 0 obj\n" % n + body + b"\nendobj\n"
    xref = len(out)
    out += b"xref\n" + b"".join(b"%d 1\n%010d 00000 n \n" % (n, at[n]) for n in sorted(at)) + b"trailer\n<</Size %d /Root %d 0 R /Prev %d>>\nstartxref\n%d\n%%%%EOF\n" % (size + 2, root, start, xref)
    a = out.index(b"/Contents <", at[size + 1]) + 10
    b = a + room * 2 + 2
    span = b"/ByteRange [0 %010d %010d %010d]" % (a, b, len(out) - b)
    r = out.index(b"/ByteRange [", at[size + 1])
    out[r:r + len(span)] = span
    key = rsa.generate_private_key(65537, 2048)
    name = x509.Name([x509.NameAttribute(x509.NameOID.COMMON_NAME, t["signer"]), x509.NameAttribute(x509.NameOID.ORGANIZATION_NAME, "SalPDF")])
    day = datetime.datetime(2026, 12, 1)
    cert = x509.CertificateBuilder().subject_name(name).issuer_name(name).public_key(key.public_key()).serial_number(x509.random_serial_number()).not_valid_before(day).not_valid_after(day + datetime.timedelta(3650)).sign(key, hashes.SHA256())
    cms = pkcs7.PKCS7SignatureBuilder().set_data(bytes(out[:a] + out[b:])).add_signer(cert, key, hashes.SHA256()).sign(serialization.Encoding.DER, [pkcs7.PKCS7Options.DetachedSignature, pkcs7.PKCS7Options.Binary])
    out[a + 1:a + 1 + len(cms) * 2] = cms.hex().upper().encode()
    path.write_bytes(out)


def logo(out):
    """A logo on white, as they usually come: for removing the background."""
    from PIL import Image, ImageDraw
    s = 4
    image = Image.new("RGB", (480 * s, 300 * s), "white")
    d = ImageDraw.Draw(image)
    c = lambda *v: [x * s for x in v]
    d.ellipse(c(330, 95, 420, 185), outline="#5b3420", width=22 * s)
    d.rounded_rectangle(c(110, 80, 360, 240), 60 * s, fill="#5b3420")
    d.rectangle(c(110, 80, 360, 130), fill="#5b3420")
    d.rounded_rectangle(c(80, 252, 390, 272), 10 * s, fill="#e8803a")
    for x in (180, 235, 290):
        d.line(c(x, 62, x + 10, 46, x, 30), fill="#e8803a", width=9 * s, joint="curve")
    image.resize((480, 300), Image.LANCZOS).save(out, optimize=True)


for lang, t in T.items():
    folder = OUT / lang
    folder.mkdir(exist_ok=True)
    name = lambda k: folder / (t["names"][k] + ".pdf")
    pdf(t["names"]["proposal"], proposal(t), name("proposal"), lang)
    pdf(t["names"]["sponsor"], sponsor(t), name("sponsor"), lang)
    pdf(t["names"]["prices"], prices(t, lang), name("prices"), lang)
    scan(t, name("scan"), lang)
    check = "<svg viewBox='0 0 24 24' style='width:12mm;vertical-align:middle;margin-right:4mm'><path d='M3 13l6 6L21 5' fill='none' stroke='#16803c' stroke-width='3'/></svg>"
    pdf(t["names"]["signed"], [page(f"<h2>{t['contract']}</h2><p>{t['c'][0]}</p><p style='margin-top:6mm'>{t['c'][1]}</p><div style='margin-top:26mm;border:1px solid #9fb0ab;border-radius:3mm;padding:7mm;width:120mm'>{check}<span style='font-size:13pt'>{t['signed']}<br><b style='font-size:16pt'>{t['signer']}</b></span></div>")], name("signed"), lang)
    sign(name("signed"), t)
logo(OUT / "logo.png")
