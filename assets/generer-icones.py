"""Génère les icônes de la zone de notification (variantes A à D) : SVG dans assets/, .ico dans src/Algosafe.Agent/Assets/.

Dessins sur une grille de 16 px (taille de la zone de notification à 100 %), pour rester nets en petit.
Trois états par variante : normal, pastille d'alerte orange, toute l'icône en rouge (réglage « En cas de problème »).
L'exe et les fenêtres utilisent la variante A (algosafe.ico).

Usage : python3 assets/generer-icones.py   (nécessite cairosvg)
"""
import io, os, struct
import cairosvg

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SIZES = (16, 20, 24, 32, 40, 48, 64, 256)
PASTILLE = ('<circle cx="12" cy="12" r="3.6" fill="#E8590C" stroke="#FFFFFF" stroke-width="1"/>'
            '<rect x="11.4" y="9.6" width="1.2" height="3" rx=".5" fill="#FFFFFF"/><circle cx="12" cy="13.9" r=".65" fill="#FFFFFF"/>')

def cadenas(anse, corps, trou):
    return (f'<path d="M5 7.5 V5 a3 3 0 0 1 6 0 V7.5" fill="none" stroke="{anse}" stroke-width="2"/>'
            f'<rect x="2" y="7" width="12" height="8.2" rx="1.6" fill="{corps}"/>'
            f'<circle cx="8" cy="10.3" r="1.6" fill="{trou}"/><rect x="7.25" y="10.5" width="1.5" height="2.8" rx=".4" fill="{trou}"/>')

def tuile(fond):
    return (f'<rect x="1" y="1" width="14" height="14" rx="3" fill="{fond}"/>'
            '<path fill-rule="evenodd" fill="#FFFFFF" d="M6.6 3 H9.4 L13 13 H10.6 L9.95 11 H6.05 L5.4 13 H3 Z M6.75 9 H9.25 L8 5.3 Z"/>')

def disque(fond):
    return (f'<circle cx="8" cy="8" r="7.2" fill="{fond}"/><circle cx="8" cy="6.4" r="2.5" fill="#FFFFFF"/>'
            '<path d="M6.7 7.5 H9.3 L10 12.2 H6 Z" fill="#FFFFFF"/>')

def dossier(arriere, avant, anse, corps, trou):
    return (f'<path d="M1 3.6 a.8 .8 0 0 1 .8 -.8 H5.6 L7 4.2 H14.2 a.8 .8 0 0 1 .8 .8 V13 H1 Z" fill="{arriere}"/>'
            f'<path d="M1 6 H15 V13.2 a.8 .8 0 0 1 -.8 .8 H1.8 a.8 .8 0 0 1 -.8 -.8 Z" fill="{avant}"/>'
            f'<path d="M9.6 9.6 V8.4 a2.15 2.15 0 0 1 4.3 0 V9.6" fill="none" stroke="{anse}" stroke-width="1.5"/>'
            f'<rect x="7.9" y="9.3" width="7.7" height="6.4" rx="1.2" fill="{corps}" stroke="#FFFFFF" stroke-width=".8"/>'
            f'<rect x="11.15" y="11.2" width="1.2" height="2.4" rx=".5" fill="{trou}"/>')

ROUGE, ROUGE_FONCE = "#D13438", "#A4262C"
VARIANTES = {
    "a": (cadenas("#C98612", "#F7A90E", "#3A2400"), cadenas(ROUGE_FONCE, ROUGE, "#FFFFFF")),
    "b": (tuile("#0E8C7A"), tuile(ROUGE)),
    "c": (disque("#1E9E5A"), disque(ROUGE)),
    "d": (dossier("#D9961A", "#FFC83D", "#14325C", "#1F5FA8", "#FFFFFF"), dossier(ROUGE_FONCE, ROUGE, "#FFFFFF", "#FFFFFF", ROUGE)),
}

def svg(body):
    return f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16">{body}</svg>'

def ico(svg_text):
    """Fichier .ico à entrées PNG, chaque taille dessinée à sa taille (256 px notée 0 dans l'en-tête)."""
    pngs = [cairosvg.svg2png(bytestring=svg_text.encode(), output_width=s, output_height=s) for s in SIZES]
    out = io.BytesIO()
    out.write(struct.pack("<HHH", 0, 1, len(pngs)))
    offset = 6 + 16 * len(pngs)
    for s, p in zip(SIZES, pngs):
        out.write(struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(p), offset))
        offset += len(p)
    for p in pngs: out.write(p)
    return out.getvalue()

def write(path, data):
    with open(os.path.join(ROOT, path), "wb") as f: f.write(data if isinstance(data, bytes) else data.encode())

for vid, (normal, rouge) in VARIANTES.items():
    for suffix, body in (("", normal), ("-pastille", normal + PASTILLE), ("-rouge", rouge)):
        text = svg(body)
        write(f"assets/zone-{vid}{suffix}.svg", text)
        write(f"src/Algosafe.Agent/Assets/algosafe-zone-{vid}{suffix}.ico", ico(text))
# Icône de l'exe, du raccourci et de la page web : variante A.
write("assets/algosafe.svg", svg(VARIANTES["a"][0]))
write("src/Algosafe.Agent/Assets/algosafe.ico", ico(svg(VARIANTES["a"][0])))
