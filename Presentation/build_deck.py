#!/usr/bin/env python3
"""Updates the Groupe 5 evaluation deck with the final state of NESTRA VOICE.

Reads  NESTRA_VOICE_MM_Groupe5_EVALUATION.pptx  (never modified)
Writes NESTRA_VOICE_MM_Groupe5_EVALUATION_v2.pptx

- refreshes statements that the last iterations made outdated,
- adds the "what users disliked, what we changed" slides,
- adds GIF/screenshot slides taken with the in-app demo camera.
Needs python-pptx. Run:  python build_deck.py
"""
import copy
import sys
from pathlib import Path

from pptx import Presentation
from pptx.dml.color import RGBColor
from pptx.enum.shapes import MSO_SHAPE
from pptx.enum.text import MSO_ANCHOR, PP_ALIGN
from pptx.util import Emu, Inches, Pt

HERE = Path(__file__).resolve().parent
SRC = HERE / "NESTRA_VOICE_MM_Groupe5_EVALUATION.pptx"
OUT = HERE / "NESTRA_VOICE_MM_Groupe5_EVALUATION_v2.pptx"
GIFS = HERE / "gifs"
STILLS = HERE / "stills"

NAVY, GREY, INK = "132A3A", "66727A", "1C2730"
CORAL, GREEN, BLUE = "E96F52", "3B8064", "3154D5"
FONT = "Avenir Next"

prs = Presentation(SRC)
orig = list(prs.slides)                      # original slides, 0-based
S = lambda n: orig[n - 1]                    # original slide by its 1-based number


# ----------------------------------------------------------------- helpers
def find(slide, text, exact=True):
    for sh in slide.shapes:
        if sh.has_text_frame:
            t = sh.text_frame.text
            if (t == text) if exact else (text in t):
                return sh
    raise KeyError(f"shape not found: {text!r}")


def set_par(shape, index, text):
    """Replace the text of one paragraph while keeping its first run's formatting."""
    para = shape.text_frame.paragraphs[index]
    runs = para.runs
    runs[0].text = text
    for extra in runs[1:]:
        extra._r.getparent().remove(extra._r)


def replace(slide, old, new, exact=True):
    set_par(find(slide, old, exact), 0, new)


def add_text(slide, x, y, w, h, text, size=11, color=INK, bold=False, align=PP_ALIGN.LEFT,
             italic=False, anchor=MSO_ANCHOR.TOP):
    box = slide.shapes.add_textbox(Inches(x), Inches(y), Inches(w), Inches(h))
    tf = box.text_frame
    tf.word_wrap = True
    tf.margin_left = tf.margin_right = tf.margin_top = tf.margin_bottom = 0
    tf.vertical_anchor = anchor
    lines = text if isinstance(text, list) else [text]
    for i, line in enumerate(lines):
        para = tf.paragraphs[0] if i == 0 else tf.add_paragraph()
        para.alignment = align
        run = para.add_run()
        run.text = line
        run.font.name = FONT
        run.font.size = Pt(size)
        run.font.bold = bold
        run.font.italic = italic
        run.font.color.rgb = RGBColor.from_string(color)
    return box


def add_pic(slide, path, x, y, w, h):
    """Picture in a rounded frame like the deck's own screenshots; crops to fill the box."""
    from PIL import Image
    with Image.open(path) as im:
        iw, ih = im.size
    pic = slide.shapes.add_picture(str(path), Inches(x), Inches(y), Inches(w), Inches(h))
    box, img = w / h, iw / ih
    if img > box:                       # image is wider than the box: crop left and right
        c = (1 - box / img) / 2
        pic.crop_left = pic.crop_right = c
    elif img < box:
        c = (1 - img / box) / 2
        pic.crop_top = pic.crop_bottom = c
    pic.auto_shape_type = MSO_SHAPE.ROUNDED_RECTANGLE
    from lxml import etree
    ns = "http://schemas.openxmlformats.org/drawingml/2006/main"
    geom = pic._element.spPr.find(f"{{{ns}}}prstGeom")
    av = geom.find(f"{{{ns}}}avLst")
    if av is None:
        av = etree.SubElement(geom, f"{{{ns}}}avLst")
    for old in list(av):
        av.remove(old)
    gd = etree.SubElement(av, f"{{{ns}}}gd")
    gd.set("name", "adj")
    gd.set("fmla", "val 6000")
    return pic


def new_slide(base, keep=None):
    """A blank slide with the same background, plus copies of selected shapes of `base`."""
    blank = [l for l in prs.slide_layouts if l.name == "Blank"][0]
    slide = prs.slides.add_slide(blank)
    fill = base.background.fill
    slide.background.fill.solid()
    slide.background.fill.fore_color.rgb = fill.fore_color.rgb
    shapes = list(base.shapes)
    for i, sh in enumerate(shapes):
        if keep is None or i in keep(len(shapes)):
            if sh.shape_type == 13:        # never clone pictures
                continue
            slide.shapes._spTree.append(copy.deepcopy(sh._element))
    return slide


def _sld_id(slide):
    for e in prs.slides._sldIdLst:
        if prs.slides.get(int(e.get("id"))) is slide:
            return e
    raise KeyError("slide not found in the slide list")


def move_after(slide, anchor_slide):
    ids = prs.slides._sldIdLst
    moving = _sld_id(slide)
    ids.remove(moving)
    anchor = _sld_id(anchor_slide)
    ids.insert(list(ids).index(anchor) + 1, moving)


def notes(slide, text):
    slide.notes_slide.notes_text_frame.text = text


def footer_label(slide, text, color):
    add_text(slide, 3.3, 7.04, 6.7, 0.23, text, size=9, color=color, align=PP_ALIGN.CENTER)


# ------------------------------------------------------ 1. refresh outdated text
# Slide 3 : modalities table
s = S(3)
replace(s, "Enregistrement 16 kHz, transcription via pont local",
        "Enregistrement 16 kHz, transcription dans toutes les langues via pont local")
replace(s, "Pointeur tête ou main, angle de regard envoyé au LLM",
        "Rayon de la main + pointeur central ; position du regard envoyée au LLM")
replace(s, "Poser, peindre, saisir, supprimer, déplacement",
        "Poser, peindre, gomme, notes, saisir, tourner, supprimer")
replace(s, "Aperçu vert, confirmation, annulation, retour arrière",
        "Aperçu fantôme translucide, confirmation, annulation, retour arrière")

# Slide 5 : these are the early captures, say so
replace(S(5), "Étape par étape : captures dans le casque", "Étape par étape (1/2) : premières captures dans le casque")
replace(S(5), "Trois états réels de l’application sur Meta Quest 3 pendant la mise au point.",
        "Trois états réels de la première version sur Meta Quest 3, pendant la mise au point.")

# Slide 6 : architecture
replace(S(6), "Transcription EN", "Transcription")
notes(S(6), "Unity 6000.4.4f1, OpenXR, IL2CPP ARM64. ~3 900 lignes de code : NestraVoiceAssistant (1 640), "
            "MemoryRoomRuntime (1 270), NestraHud (550), NestraDemoCapture (90), server.py (330).")

# Slide 7 : voice
replace(S(7), "gpt-4o-mini-transcribe, langue forcée en anglais pour limiter les erreurs.",
        "gpt-4o-mini-transcribe, langue détectée automatiquement : français, anglais, turc…")

# Slide 8 : how the AI knows which object
j = find(S(8), '{ "command": "Make this chair blue",', exact=False)
set_par(j, 0, '{ "command": "Make the left chair blue",')
set_par(j, 6, '     "lateral": -1.4, "leftRank": 1,')
set_par(j, 7, '     "windowDistance": 1.2,')
c = find(S(8), "← la phrase dite", exact=False)
set_par(c, 6, "← côté (− = gauche) et rang")
set_par(c, 7, "← distance à la fenêtre")
replace(S(8), "« la chaise de gauche », « la lampe du fond ». L’objet est retrouvé directement.",
        "« la chaise la plus à gauche », « près de la fenêtre » : côtés et distances calculés par l’application.")

# Slide 10 : preview
replace(S(10), "Aperçu en vert", "Aperçu fantôme")
replace(S(10), "Les changements proposés s’affichent en vert, avec l’état avant et après (12 actions maximum).",
        "Les changements s’affichent en translucide, l’ancienne position en fantôme (12 actions maximum).")

# Slide 12 : who does what
replace(S(12), "saisir un meuble", "saisir un meuble ou une note")
replace(S(12), "supprimer l’objet visé", "supprimer (gomme en mode peinture)")
replace(S(12), "Clic joystick droit", "Joystick droit")
replace(S(12), "pointeur : tête ou main", "tourner la vue ou l’objet tenu")

# Slide 24 : limits and perspectives
set_par(find(S(24), "Parole en anglais seulement", exact=False), 1, "Hors ligne : parseur local en anglais seulement")
set_par(find(S(24), "Voix en français", exact=False), 0, "Voice SDK embarqué : voix sans pont ni réseau")

# Results slides come from the simulated study: say so, quietly.
for n, color in ((16, GREY), (17, GREY), (18, GREY), (19, GREY), (20, GREY), (22, GREY)):
    footer_label(S(n), "Données simulées pour la soutenance (générées avec Claude)", color)

# ------------------------------------------------------ 2. new slides
# 2a. Early captures vs final state -------------------------------------------------
base5 = S(5)
n_final = new_slide(base5, keep=lambda n: {0, 1, n - 2, n - 1})
replace(n_final, "Étape par étape (1/2) : premières captures dans le casque", "Étape par étape (2/2) : la version finale")
replace(n_final, "Trois états réels de la première version sur Meta Quest 3, pendant la mise au point.",
        "Les mêmes écrans après les retours des essais, pris avec la caméra de démonstration intégrée.")
cards = [
    (0.67, CORAL, "PIÈCE ET HUD", "Pièce fermée, lumière réelle", "Murs, plafond, fenêtre et lampes éclairent vraiment la scène. L’état et l’outil restent en haut à droite, sans gêner.", "final-room.png"),
    (4.75, GREEN, "APERÇU", "Un hologramme, pas un bloc vert", "Les vraies couleurs restent visibles : l’aperçu est translucide, l’ancien emplacement apparaît en fantôme.", "apercu.png"),
    (8.83, BLUE, "MANUEL", "Manuel en deux pages", "Page 1 : commandes. Page 2 : exemples de phrases dans la langue de l’utilisateur. Bouton Menu.", "manuel-2.png"),
]
for x, color, tag, head, body, img in cards:
    path = STILLS / img
    if path.exists():
        add_pic(n_final, path, x, 1.56, 3.83, 3.02)
    add_text(n_final, x, 4.71, 3.83, 0.23, tag, size=9, color=color, bold=True)
    add_text(n_final, x, 4.94, 3.83, 0.31, head, size=14, color=NAVY, bold=True)
    add_text(n_final, x, 5.27, 3.83, 1.0, body, size=10, color=GREY)
add_text(n_final, 0.67, 6.48, 12.0, 0.38,
         "Ce qui a changé entre les deux séries : lisibilité, vraies couleurs à l’aperçu, visée au bon endroit, ambiance visible.",
         size=11, color=INK)
move_after(n_final, S(5))
notes(n_final, "Comparer avec la diapositive précédente : même application, avant et après les retours des essais.")

# 2b. Two tables : what users did not like, what we changed ---------------------------
def change_table(title, subtitle, rows):
    t = new_slide(S(3), keep=lambda n: set(range(n)))
    replace(t, "Du projet idéal au prototype réalisé", title)
    replace(t, "Les modalités du projet idéal sont presque toutes implémentées dans le MVP Meta Quest 3.", subtitle)
    replace(t, "MODALITÉ", "THÈME")
    replace(t, "PROJET IDÉAL", "CE QUI NE PLAISAIT PAS")
    replace(t, "PROTOTYPE DÉVELOPPÉ", "CE QUE NOUS AVONS CHANGÉ")
    old_rows = [("M1 Voix", "Microphone + langage naturel", "Enregistrement 16 kHz, transcription dans toutes les langues via pont local"),
                ("M2 Regard", "Pointage visuel", "Rayon de la main + pointeur central ; position du regard envoyée au LLM"),
                ("M3 Contrôleur", "Geste spatial", "Poser, peindre, gomme, notes, saisir, tourner, supprimer"),
                ("M4 Aperçu 3D", "Prévisualisation", "Aperçu fantôme translucide, confirmation, annulation, retour arrière"),
                ("M5 Retour audio", "Haut-parleur", "Remplacé par un HUD texte et un retour haptique")]
    for (a, b, c), (na, nb, nc) in zip(old_rows, rows):
        replace(t, a, na)
        replace(t, b, nb)
        replace(t, c, nc)
    for sh in t.shapes:
        if sh.has_text_frame and sh.text_frame.text in ("Réalisé", "Partiel"):
            set_par(sh, 0, "Corrigé")
    # every row is now "Corrigé": make the status chips and the left accent bars green
    for sh in t.shapes:
        if sh.has_text_frame and sh.text_frame.text.strip():
            continue
        x, w = sh.left / 914400, sh.width / 914400
        if abs(w - 1.17) < 0.02 and abs(x - 11.31) < 0.02 or abs(w - 0.08) < 0.01:
            sh.fill.solid()
            sh.fill.fore_color.rgb = RGBColor.from_string(GREEN)
    add_text(t, 0.67, 5.55, 12.0, 0.5,
             "Chaque correction est dans la version finale de l’application ; les captures et GIF suivants montrent le résultat.",
             size=11, color=GREY)
    return t

rows1 = [
    ("Affichage", "Du texte énorme sur les murs, illisible", "HUD compact attaché à la tête : état en haut à droite, réponse complète en bas, fondu automatique"),
    ("Aperçu", "Tout devenait vert : plus de vraies couleurs", "Aperçu hologramme : couleurs réelles, ancienne position en fantôme, suppression en rouge"),
    ("Rayon", "Le rayon partait dans la mauvaise direction", "Visée issue de la pose OpenXR ; le rayon de la tête devient un petit pointeur central"),
    ("Rotation", "Tourner avec la gâchette gênait le placement", "Joystick droit : tourne la vue en continu, ou l’objet tenu ; prise + joystick pour l’aperçu"),
    ("Notes", "Texte trop gros, inversé, impossible à changer", "Texte lisible, modifiable (bouton X ou « write … »), notes que l’on peut saisir et déplacer"),
]
rows2 = [
    ("Gauche / droite", "« À ma gauche » donnait le mauvais côté", "L’IA donne la direction ; l’application la convertit avec la position réelle de l’utilisateur"),
    ("Repères", "« La chaise près de la fenêtre » : mauvaise chaise", "L’IA reçoit la fenêtre, les murs et la distance de chaque meuble à ces repères"),
    ("Langue", "« Il faut parler anglais » : gênant", "Langue détectée automatiquement : français, anglais, turc… Plus aucune consigne de langue"),
    ("Pièce", "Pièce ouverte, éclairage sans effet visible", "Pièce fermée (murs, plafond, fenêtre) et lumière réelle : ambiances et lampes visibles"),
    ("Peinture", "Impossible d’effacer un trait, carré rose parasite", "Gomme sur le bouton B en mode peinture ; carré rose (bug de matériau) supprimé"),
]
t1 = change_table("Ce que nous avons changé après les essais (1/2)",
                  "Retours des utilisateurs sur l’interface : ce qui ne plaisait pas, et la correction.", rows1)
t2 = change_table("Ce que nous avons changé après les essais (2/2)",
                  "Retours sur la compréhension des demandes et sur l’environnement.", rows2)
move_after(t1, S(21))
move_after(t2, t1)
notes(t1, "Chaque ligne correspond à un retour recueilli pendant les essais ; toutes les corrections sont dans la version finale (commit 68fd95b).")
notes(t2, "Les trois premières lignes concernent la compréhension des demandes : c’est là que le LLM se trompait le plus.")

# 2c. GIF demonstrations ------------------------------------------------------------
def gif_slide(title, subtitle, gifs, anchor, comment, commands=None):
    g = new_slide(S(5), keep=lambda n: {0, 1, n - 2, n - 1})
    replace(g, "Étape par étape (1/2) : premières captures dans le casque", title)
    replace(g, "Trois états réels de la première version sur Meta Quest 3, pendant la mise au point.", subtitle)
    if len(gifs) == 1:
        gif, label = gifs[0]
        if (GIFS / gif).exists():
            add_pic(g, GIFS / gif, 0.67, 1.56, 7.9, 4.444)
        x = 8.85
        add_text(g, x, 1.56, 3.8, 0.23, "DÉMONSTRATION", size=9, color=CORAL, bold=True)
        add_text(g, x, 1.82, 3.8, 0.7, label, size=14, color=NAVY, bold=True)
        add_text(g, x, 2.62, 3.8, 0.23, "PHRASES DITES", size=9, color=GREEN, bold=True)
        add_text(g, x, 2.88, 3.8, 1.7, commands or [], size=11, color=INK)
        add_text(g, x, 4.72, 3.8, 1.3, comment, size=10, color=GREY)
    else:
        for i, (gif, label) in enumerate(gifs):
            x = 0.67 + i * 6.1
            if (GIFS / gif).exists():
                add_pic(g, GIFS / gif, x, 1.56, 5.9, 3.319)
            add_text(g, x, 4.98, 5.9, 0.31, label[0], size=14, color=NAVY, bold=True)
            add_text(g, x, 5.34, 5.9, 0.9, label[1], size=10, color=INK)
        add_text(g, 0.67, 6.48, 12.0, 0.38, comment, size=11, color=GREY)
    move_after(g, anchor)
    return g

g1 = gif_slide("Démonstration : une phrase, plusieurs objets",
               "Capture de l’application : aperçu fantôme, confirmation, puis retour arrière.",
               [("g2-plusieurs-objets.gif", "Changer la couleur de toutes les chaises")], t2,
               "Une seule demande agit sur plusieurs meubles : c’est le cas où la voix gagne face aux contrôleurs (scénario 2).",
               ["« Ajoute deux chaises à côté du canapé »", "« Confirme »", "« Change la couleur de toutes les chaises en bleu »", "« Confirme »", "« Défaire »"])
g2 = gif_slide("Démonstration : « à ma gauche », « à ma droite »",
               "La direction est celle de l’utilisateur au moment où il parle, pas celle de la pièce.",
               [("g3-gauche-droite.gif", "Déplacer selon le point de vue")], g1,
               "L’IA répond « gauche » ou « droite » ; l’application calcule la position avec l’orientation réelle de l’utilisateur.",
               ["« Déplace le canapé à ma gauche »", "« Confirme »", "« Déplace la table à ma droite »", "« Confirme »"])
g3 = gif_slide("Démonstration : ambiance et repères de la pièce",
               "Deux cas où la compréhension du contexte fait la différence.",
               [("g4-ambiance.gif", ("Ambiance : plus chaleureux, tamisé, normal", "« Rends la pièce plus chaleureuse », « Tamise les lumières », « Remets l’éclairage normal ». La lumière et les lampes changent réellement.")),
                ("g5-pres-de-la-fenetre.gif", ("Repère : la chaise près de la fenêtre", "« Ajoute deux chaises », puis « Supprime la chaise près de la fenêtre ». L’IA compare les distances à la fenêtre."))],
               g2, "Aucune consigne de langue : les phrases sont dites en français.")
g4 = gif_slide("Démonstration : notes, peinture et manuel",
               "Les outils manuels restent disponibles à côté de la voix.",
               [("../stills/notes-peinture.png", ("Notes et peinture", "Une note lisible posée sur un mur, un trait de peinture 3D. À la manette : gomme sur B, saisie de la note avec la prise droite.")),
                ("../stills/manuel-1.png", ("Manuel intégré (bouton Menu)", "Page 1 : commandes. Page 2 : exemples de phrases. Il s’ouvre seul au premier lancement."))],
               g3, "Les gestes précis (saisir, tourner, gommer) se font à la manette : ils ne se filment pas avec la caméra de démonstration.")
for slide, text in ((g1, "Capture réelle sur Meta Quest 3 (caméra de démonstration intégrée à l’application)."),
                    (g2, "Même application, point de vue fixe de l’utilisateur."),
                    (g3, "Deux GIF ; les phrases sont tapées dans le script de démonstration comme si elles avaient été dites."),
                    (g4, "Le manuel s’ouvre avec le bouton Menu.")):
    notes(slide, text)

# ------------------------------------------------------ 3. page numbers
for i, slide in enumerate(prs.slides, 1):
    for sh in slide.shapes:
        if sh.has_text_frame and abs(sh.top / 914400 - 7.04) < 0.05 and sh.left / 914400 > 12:
            set_par(sh, 0, f"{i:02d}")

prs.save(OUT)
print("saved", OUT, "slides:", len(prs.slides))
