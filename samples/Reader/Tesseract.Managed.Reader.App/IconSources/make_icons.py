"""Makes the icons of the Reader: Assets/Icons.axaml (vector images for the light and the dark theme) and an SVG file
of each icon in IconSources/svg, to look at or to edit in a drawing program.

The icons are drawn here on a 24 by 24 grid, in SVG terms. Run the script after a change:

    python IconSources/make_icons.py
"""

import os
import re

# The palette. "slate" and "paper" depend on the theme; the other colors are the same in both.
COLORS = {
    "blue": "#2F7BF5", "blue2": "#7AAEFF", "green": "#1E9E62", "mint": "#E6F6EE", "amber": "#F2A516",
    "amber2": "#FFD36B", "red": "#E5484D", "purple": "#7C5CF0", "orange": "#F07A1A", "ink": "#5B6575",
    "white": "#FFFFFF", "white55": "#8CFFFFFF", "blue2_35": "#597AAEFF",
}
THEMES = {
    "Light": {"slate": "#5B6575", "paper": "#FFFFFF"},
    "Dark": {"slate": "#AEB6C4", "paper": "#3A404B"},
}


def path(d, fill=None, stroke=None, width=0.0):
    return {"d": d, "fill": fill, "stroke": stroke, "width": width}


def rect(x, y, w, h, r=0.0, **kw):
    if r == 0:
        return path(f"M{x} {y}h{w}v{h}h{-w}z", **kw)
    return path(f"M{x + r} {y}H{x + w - r}A{r} {r} 0 0 1 {x + w} {y + r}V{y + h - r}A{r} {r} 0 0 1 {x + w - r} {y + h}"
                f"H{x + r}A{r} {r} 0 0 1 {x} {y + h - r}V{y + r}A{r} {r} 0 0 1 {x + r} {y}z", **kw)


def circle(cx, cy, r, **kw):
    return path(f"M{cx - r} {cy}A{r} {r} 0 1 0 {cx + r} {cy}A{r} {r} 0 1 0 {cx - r} {cy}z", **kw)


def magnifier(plus):
    sign = "M7.5 10.5h6M10.5 7.5v6" if plus else "M7.5 10.5h6"
    return [circle(10.5, 10.5, 7, fill="blue2_35", stroke="blue", width=2),
            path("M15.8 15.8l4.7 4.7", stroke="slate", width=3),
            path(sign, stroke="blue", width=2)]


ICONS = {
    # An open book, the left page darker than the right one.
    "IconOpen": [
        path("M12 6.2C9.8 4.6 6.6 4.1 2.5 4.6v14.2c4.1-.5 7.3 0 9.5 1.6z", fill="blue"),
        path("M12 6.2c2.2-1.6 5.4-2.1 9.5-1.6v14.2c-4.1-.5-7.3 0-9.5 1.6z", fill="blue2"),
        path("M5 8.6c1.6-.1 3 .1 4.4.6M5 11.4c1.6-.1 3 .1 4.4.6M5 14.2c1.6-.1 3 .1 4.4.6"
             "M14.6 9.2c1.4-.5 2.8-.7 4.4-.6M14.6 12c1.4-.5 2.8-.7 4.4-.6", stroke="white", width=1.3),
    ],
    # A folder with a page in it.
    "IconFolder": [
        path("M2.5 6.5a2 2 0 0 1 2-2h4.2l2 2h8.8a2 2 0 0 1 2 2v9.5a2 2 0 0 1-2 2h-15a2 2 0 0 1-2-2z", fill="amber"),
        rect(6, 7.2, 12, 9, 1, fill="white"),
        path("M8 10h8M8 12.5h6", stroke="ink", width=1.2),
        path("M2.5 11a2 2 0 0 1 2-2h15a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2h-15a2 2 0 0 1-2-2z", fill="amber2"),
    ],
    # A page of text in a viewfinder.
    "IconRecognize": [
        rect(6.5, 5.5, 11, 13, 1.5, fill="mint"),
        path("M8.8 9h6.4M8.8 11.8h6.4M8.8 14.6h4", stroke="green", width=1.5),
        path("M3.5 8V4.8a1.3 1.3 0 0 1 1.3-1.3H8M16 3.5h3.2a1.3 1.3 0 0 1 1.3 1.3V8M20.5 16v3.2a1.3 1.3 0 0 1-1.3 1.3H16"
             "M8 20.5H4.8a1.3 1.3 0 0 1-1.3-1.3V16", stroke="green", width=2.2),
    ],
    # A white square on a red circle.
    "IconStop": [
        circle(12, 12, 9.5, fill="red"),
        rect(8.5, 8.5, 7, 7, 1.2, fill="white"),
    ],
    # Two speech bubbles: a Latin A and a Cyrillic Ya.
    "IconLanguages": [
        path("M2.5 5.5a2 2 0 0 1 2-2h8a2 2 0 0 1 2 2v6a2 2 0 0 1-2 2H8l-3 2.5v-2.5h-.5a2 2 0 0 1-2-2z", fill="blue"),
        path("M6 11.3l2.5-6 2.5 6M7 9.2h3", stroke="white", width=1.4),
        path("M21.5 11.5a2 2 0 0 0-2-2h-7a2 2 0 0 0-2 2v6a2 2 0 0 0 2 2h4l3 2.5v-2.5a2 2 0 0 0 2-2z", fill="orange"),
        path("M18 17.5v-6h-2a1.8 1.8 0 0 0 0 3.6h2M16 15.1l-2 2.4", stroke="white", width=1.4),
    ],
    # A tray with an arrow going out.
    "IconExport": [
        path("M3.5 12.5h4l1.5 2.5h6l1.5-2.5h4V18a2.5 2.5 0 0 1-2.5 2.5H6A2.5 2.5 0 0 1 3.5 18z", fill="purple"),
        path("M12 13V3.8M8 7.5l4-4 4 4", stroke="purple", width=2.2),
    ],
    # Three sliders on a plate.
    "IconSettings": [
        rect(2.5, 2.5, 19, 19, 4, fill="slate"),
        path("M6.5 8h11M6.5 12h11M6.5 16h11", stroke="white55", width=1.4),
        circle(14.5, 8, 1.9, fill="white"),
        circle(9, 12, 1.9, fill="white"),
        circle(13, 16, 1.9, fill="white"),
    ],
    # A page with its blocks in the colors of the legend: text, picture, table.
    "IconBlocks": [
        rect(3.5, 2.5, 17, 19, 1.8, fill="paper", stroke="slate", width=1.2),
        rect(6, 5, 12, 4, 0.8, fill="blue"),
        rect(6, 11, 6.5, 7.5, 0.8, fill="green"),
        rect(14, 11, 4, 7.5, 0.8, fill="orange"),
    ],
    "IconZoomIn": magnifier(True),
    "IconZoomOut": magnifier(False),
    # A page between four corners.
    "IconFit": [
        rect(8, 7, 8, 10, 1, fill="blue"),
        path("M3.5 8.5v-5h5M15.5 3.5h5v5M20.5 15.5v5h-5M8.5 20.5h-5v-5", stroke="slate", width=2),
    ],
}

NUMBER = re.compile(r"[A-Za-z]|-?(?:\d+\.?\d*|\.\d+)")


def clean(d):
    """The path data with every number and command apart, the way any parser reads it."""
    out = []
    for token in NUMBER.findall(d):
        if token[0].isalpha():
            out.append(token)
        else:
            value = float(token)
            out.append(f"{value:.3f}".rstrip("0").rstrip(".") if value != int(value) else str(int(value)))
    return " ".join(out)


def color(name, theme):
    return THEMES[theme].get(name) or COLORS[name]


def svg(parts, theme):
    lines = ['<svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24">']
    for p in parts:
        attrs = f'd="{clean(p["d"])}"'
        if p["fill"]:
            c = color(p["fill"], theme)
            attrs += f' fill="#{c[-6:]}"' + (f' fill-opacity="{int(c[1:3], 16) / 255:.2f}"' if len(c) == 9 else "")
        else:
            attrs += ' fill="none"'
        if p["stroke"]:
            c = color(p["stroke"], theme)
            attrs += f' stroke="#{c[-6:]}" stroke-width="{p["width"]:g}" stroke-linecap="round" stroke-linejoin="round"'
            if len(c) == 9:
                attrs += f' stroke-opacity="{int(c[1:3], 16) / 255:.2f}"'
        lines.append(f"  <path {attrs}/>")
    lines.append("</svg>")
    return "\n".join(lines) + "\n"


def xaml(name, parts, theme, indent):
    pad = " " * indent
    out = [f'{pad}<DrawingImage x:Key="{name}">', f"{pad}  <DrawingGroup>",
           f'{pad}    <GeometryDrawing Brush="Transparent" Geometry="M0 0H24V24H0Z" />']
    for p in parts:
        brush = f' Brush="{color(p["fill"], theme)}"' if p["fill"] else ""
        if p["stroke"]:
            out.append(f'{pad}    <GeometryDrawing{brush} Geometry="{clean(p["d"])}">')
            out.append(f'{pad}      <GeometryDrawing.Pen><Pen Brush="{color(p["stroke"], theme)}" Thickness="{p["width"]:g}" '
                       f'LineCap="Round" LineJoin="Round" /></GeometryDrawing.Pen>')
            out.append(f"{pad}    </GeometryDrawing>")
        else:
            out.append(f'{pad}    <GeometryDrawing{brush} Geometry="{clean(p["d"])}" />')
    out += [f"{pad}  </DrawingGroup>", f"{pad}</DrawingImage>"]
    return out


def main():
    here = os.path.dirname(os.path.abspath(__file__))
    svg_dir = os.path.join(here, "svg")
    os.makedirs(svg_dir, exist_ok=True)
    for name, parts in ICONS.items():
        with open(os.path.join(svg_dir, name[4:].lower() + ".svg"), "w", newline="\n") as f:
            f.write(svg(parts, "Light"))

    lines = ["<!-- The icons of the app. Made by IconSources/make_icons.py: change them there, not here. -->",
             '<ResourceDictionary xmlns="https://github.com/avaloniaui"',
             '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">',
             "  <ResourceDictionary.ThemeDictionaries>"]
    for theme in THEMES:
        lines.append(f'    <ResourceDictionary x:Key="{theme}">')
        for name, parts in ICONS.items():
            lines += xaml(name, parts, theme, 6)
        lines.append("    </ResourceDictionary>")
    lines += ["  </ResourceDictionary.ThemeDictionaries>", "</ResourceDictionary>"]
    with open(os.path.join(here, "..", "Assets", "Icons.axaml"), "w", newline="\n") as f:
        f.write("\n".join(lines) + "\n")


if __name__ == "__main__":
    main()
