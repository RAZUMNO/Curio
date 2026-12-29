"""Draws the filled icons of the Silver Palace theme on a 32 grid and writes them into its Icons.axaml.

    pip install shapely && python3 docs/design/icon/silver-icons.py [preview.html]

They are drawn here, not taken from the game. What they share with its menu is the manner: solid parts beside outlined ones,
double lines, cut gaps, diamonds and four-pointed sparks.
"""
import math
import re
import sys
from pathlib import Path

from shapely import affinity
from shapely.geometry import LineString, MultiPolygon, Point, Polygon, box
from shapely.ops import unary_union

ICONS = Path(__file__).parents[3] / "src/Curio.App/Themes/SilverPalace/Icons.axaml"


def poly(*xy):
    return Polygon(xy)


def line(*xy, w=2.0, cap="flat"):
    return LineString(xy).buffer(w / 2, cap_style=cap, join_style="mitre", mitre_limit=4)


def outline(shape, w=2.0):
    """The shape as a line of its own, inside its edge."""
    return shape.difference(shape.buffer(-w, join_style="mitre", mitre_limit=4))


def disc(x, y, r):
    return Point(x, y).buffer(r, quad_segs=10)


def ring(x, y, r, w):
    return disc(x, y, r).difference(disc(x, y, r - w))


def diamond(x, y, r, ry=None):
    ry = ry or r
    return poly((x, y - ry), (x + r, y), (x, y + ry), (x - r, y))


def spark(x, y, r, waist=0.2):
    """A star of four points with hollow sides."""
    at = []
    for k in range(4):
        a, b = math.radians(90 * k - 90), math.radians(90 * k)
        p, q = (math.cos(a) * r, math.sin(a) * r), (math.cos(b) * r, math.sin(b) * r)
        c = ((p[0] + q[0]) * waist, (p[1] + q[1]) * waist)
        for t in (0, 0.25, 0.5, 0.75):
            at.append(tuple(o + (1 - t) ** 2 * u + 2 * t * (1 - t) * v + t * t * w
                            for o, u, v, w in zip((x, y), p, c, q)))
    return Polygon(at)


def mirror(shape):
    return unary_union([shape, affinity.scale(shape, -1, 1, origin=(16, 16))])


def inbox():
    # A diamond comes down into a tray whose front is folded like an envelope.
    body = poly((3, 11.6), (16, 22.6), (29, 11.6), (29, 30.8), (3, 30.8))
    fold = line((0, 13.6), (16, 27.1), (32, 13.6), w=1.7)
    foot = box(7, 26.9, 25, 28.5).difference(poly((9, 22), (16, 28.6), (23, 22)).buffer(1.2, join_style="mitre"))
    drop = diamond(16, 7.4, 6.6).difference(outline(diamond(16, 7.4, 4.1), 1.3))
    ears = mirror(poly((3, 3.6), (8.4, 3.6), (8.4, 5.8), (5.2, 5.8), (5.2, 9.8), (3, 8)))
    return [body.difference(fold).difference(foot), drop, ears]


def files():
    # Four tiles in a diamond: two solid, two in outline, and the corners of the frame round them.
    r = 6.6
    solid = [diamond(16 - 7.7, 16, r), diamond(16 + 7.7, 16, r).difference(diamond(16 + 7.7, 16, 2.1))]
    hollow = [outline(diamond(16, 16 - 7.7, r), 1.55), outline(diamond(16, 16 + 7.7, r), 1.55), diamond(16, 23.7, 2)]
    corner = poly((1.5, 1.5), (8, 1.5), (6, 3.5), (3.5, 3.5), (3.5, 6), (1.5, 8))
    corners = [affinity.rotate(corner, 90 * k, origin=(16, 16)) for k in range(4)]
    return solid + hollow + corners


def tags():
    # A solid label on a string, a second one in outline behind it, and a spark.
    label = poly((1.5, 5.5), (5.5, 1.5), (14.5, 1.5), (26, 13), (13, 26), (1.5, 14.5))
    behind = affinity.translate(label, 5, 5)
    back = outline(behind, 1.9).difference(label.buffer(1.5, join_style="mitre"))
    lines = [line((12.2, 17.6), (17.6, 12.2), w=1.7), line((15.6, 21), (21, 15.6), w=1.7)]
    return [label.difference(disc(7.4, 7.4, 2.4)).difference(unary_union(lines)), back, spark(26, 5.6, 5.4)]


def trash():
    # A bin like an urn: a lid with a diamond for a knob, ribs, and a foot.
    lid = [diamond(16, 3.5, 2.7), poly((6, 6.6), (26, 6.6), (27.8, 9.8), (4.2, 9.8))]
    body = poly((6.4, 11.6), (25.6, 11.6), (23.6, 27.2), (8.4, 27.2))
    ribs = [poly((10, 14), (11.8, 14), (12.6, 24.8), (11.2, 24.8)), box(15.1, 14, 16.9, 24.8)]
    ribs.append(affinity.scale(ribs[0], -1, 1, origin=(16, 16)))
    return lid + [body.difference(unary_union(ribs)), poly((7.6, 28.6), (24.4, 28.6), (25.8, 31), (6.2, 31))]


def jobs():
    # A pocket watch: crown and bow, the hours as cuts, one quarter solid.
    x, y = 16, 18.4
    case = ring(x, y, 12.4, 2)
    inner = disc(x, y, 8.8)
    quarter = inner.intersection(poly((x, y), (x, y - 20), (x + 20, y - 20), (x + 20, y))).difference(disc(x, y, 2.9))
    marks = [affinity.rotate(box(x - 0.9, y - 8.9, x + 0.9, y - 6), 90 * k, origin=(x, y)) for k in (2, 3)]
    hands = [line((x, y), (x, y - 7), w=2), line((x, y), (x + 6.4, y), w=2), disc(x, y, 1.9)]
    quarter = quarter.difference(unary_union(hands).buffer(1.1, join_style="mitre"))
    crown = [box(13.8, 3.6, 18.2, 5.2), ring(16, 2.9, 2.9, 1.5).intersection(box(0, -1, 32, 2.9))]
    lugs = mirror(affinity.rotate(poly((14.5, 3.6), (17.5, 3.6), (16, 6.2)), 38, origin=(x, y)))
    return [case, quarter, *marks, *hands, *crown, lugs]


def review():
    # A magnifying glass with a spark in it, a double rim on one side and a handle in two pieces.
    x, y = 12.8, 12.8
    rim = ring(x, y, 11.3, 2.1)
    glint = ring(x, y, 8, 1.5).intersection(poly((x, y), (x + 14, y - 3), (x + 3, y - 14)))
    handle = unary_union([line((20.6, 20.6), (22.6, 22.6), w=3), line((23.4, 23.4), (30, 30), w=5.2)])
    handle = handle.difference(line((23.6, 27.8), (27.8, 23.6), w=1.3))
    return [rim, glint, spark(x - 0.8, y + 0.8, 5.6), handle]


def check():
    # A shield, one half solid and one in outline, with a tick over both.
    half = [(16, 1.2), (19.5, 3.8), (28.8, 5.2), (28.8, 16), (27.4, 21), (23.6, 26), (16, 30.8)]
    shield = Polygon(half + [(32 - px, py) for px, py in reversed(half[1:-1])])
    left = shield.intersection(box(0, 0, 15.2, 32))
    right = outline(shield, 2.1).intersection(box(16.8, 0, 32, 32))
    tick = line((9.4, 15.4), (14.6, 20.8), (24, 10.4), w=2.5)
    on_left = tick.intersection(box(0, 0, 15.2, 32))
    on_right = tick.intersection(box(15.2, 0, 32, 32))
    return [left.difference(on_left), right, on_right]


def settings():
    # A cog in outline round a solid star.
    teeth = [affinity.rotate(poly((13.4, 0.8), (18.6, 0.8), (19.4, 6), (12.6, 6)), 45 * k, origin=(16, 16)) for k in range(8)]
    cog = unary_union([disc(16, 16, 11.4), *teeth])
    hole = disc(16, 16, 8.9)
    return [cog.difference(hole), spark(16, 16, 7.4, 0.26).difference(disc(16, 16, 1.5))]


def sun():
    rays = [affinity.rotate(poly((16, 0.8), (18.2, 6.4), (13.8, 6.4)), 90 * k, origin=(16, 16)) for k in range(4)]
    rays += [affinity.rotate(poly((16, 3), (17.5, 7), (14.5, 7)), 45 + 90 * k, origin=(16, 16)) for k in range(4)]
    return rays + [ring(16, 16, 8, 1.7), disc(16, 16, 4.6)]


def moon():
    crescent = disc(14, 17.5, 13).difference(disc(19.5, 12, 11))
    return [crescent, spark(22.5, 9.5, 8)]


def warning():
    tri = poly((16, 1.2), (31, 29.6), (1, 29.6))
    mark = [poly((14.2, 11.4), (17.8, 11.4), (16.9, 20.4), (15.1, 20.4)), diamond(16, 23.8, 1.9)]
    return [tri.difference(unary_union(mark))]


def error():
    cross = unary_union([line((10.4, 10.4), (21.6, 21.6), w=2.7), line((21.6, 10.4), (10.4, 21.6), w=2.7)])
    return [disc(16, 16, 14.8).difference(ring(16, 16, 13, 1.2)).difference(cross)]


DRAWN = {"Inbox": inbox, "Files": files, "Tags": tags, "Trash": trash, "Jobs": jobs, "Review": review, "Check": check,
         "Settings": settings, "Sun": sun, "Moon": moon, "Warning": warning, "Error": error,
         "EmptyInbox": inbox, "EmptyLibrary": files, "EmptySearch": review, "EmptyTrash": trash, "EmptyTags": tags}


def data(parts):
    """Path data: outer edges one way round, holes the other, so that both fill rules leave the holes open."""
    shape = unary_union(parts).simplify(0.02)
    polygons = shape.geoms if isinstance(shape, MultiPolygon) else [shape]

    def edge(points):
        return "M" + "L".join(" ".join(f"{v:.2f}".rstrip("0").rstrip(".").replace("-0.", "-.") for v in p) for p in points[:-1]) + "Z"

    from shapely.geometry.polygon import orient
    out = []
    for p in sorted(polygons, key=lambda p: (p.bounds[1], p.bounds[0])):
        p = orient(p)
        out.append(edge(list(p.exterior.coords)))
        out.extend(edge(list(hole.coords)) for hole in p.interiors)
    return "".join(out)


def main():
    drawn = {name: data(make()) for name, make in DRAWN.items()}
    if len(sys.argv) > 1:
        cells = "".join(
            f'<div><svg width="150" height="150" viewBox="0 0 32 32"><path d="{d}"/></svg>'
            f'<svg width="26" height="26" viewBox="0 0 32 32"><path d="{d}"/></svg><b>{name}</b></div>'
            for name, d in drawn.items() if not name.startswith("Empty"))
        Path(sys.argv[1]).write_text(
            "<style>body{background:#50361a;color:#f3efe2;font:14px sans-serif;display:grid;grid-template-columns:repeat(4,250px)}"
            "div{margin:12px}path{fill:#f3efe2}svg{margin-right:14px}</style>" + cells)
        return
    text = ICONS.read_text()
    for name, d in drawn.items():
        text, n = re.subn(rf'(x:Key="{name}Geometry">\s*<ctl:FilledIcon.Data>\s*<StreamGeometry>)[^<]*', rf"\g<1>{d}", text)
        assert n == 1, name
    ICONS.write_text(text)


main()
