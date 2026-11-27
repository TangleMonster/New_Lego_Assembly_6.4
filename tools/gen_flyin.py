"""
Regenerate the hard-car (77243) fly-in review xlsx from a step tree + carried directions.

Usage:
  python gen_flyin.py <tree.txt|model.dae> <dirs_source.xlsx> <out.xlsx> [flip]

- tree source: either a scene dump ('depth<TAB>kind(s|p)<TAB>name' lines, from the
  unity-mcp scene dump) OR a Studio .dae (visual_scene parsed).
- dirs_source.xlsx: an existing sheet to carry per-piece directions from (by piece name):
  fly_direction (+ sub/subsub if present, OR a single fly_direction column).
- flip (optional, default off): flip every fly/attach direction front<->back, left<->right
  (top/bottom pass through). Apply ONCE — the output is then the new baseline.

Layout (77243 sheet): every nav stop, build-then-attach order.
  global_step | kind | step | node | depth | piece_name | fly_direction | viewpoint_direction
  - reveal rows: one per piece (fly_direction = piece fly-in).
  - slide rows : one per submodel attach (fly_direction = attach direction from the submodel's
                 own pieces' sub/subsub; viewpoint from the same rep piece).
"""
import re, sys, io
sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="replace")
from openpyxl import load_workbook, Workbook
from openpyxl.styles import Font, PatternFill

EXCLUDE = {'75c08_Black', 'u9053'}


def real_part(c):
    return c.k == 'part' and c.nm not in EXCLUDE and not c.nm.startswith('_')
FLIP = {'front': 'back', 'back': 'front', 'left': 'right', 'right': 'left'}


def flip_dir(v):
    if not v:
        return v
    return FLIP.get(str(v).strip().lower(), v)


class N:
    def __init__(s, k, nid, nm):
        s.k = k; s.nid = nid; s.nm = nm; s.kids = []


def load_tree_from_scene(path):
    """scene dump: 'depth<TAB>s|p<TAB>name'. Root children are the top steps."""
    root = N('root', '', '')
    stack = [(-1, root)]
    for line in open(path, encoding="utf-8", errors="replace").read().split('\n'):
        if not line.strip():
            continue
        d, k, nm = line.split('\t')
        d = int(d)
        node = N('step' if k == 's' else 'part', nm if k == 's' else '', nm)
        while stack and stack[-1][0] >= d:
            stack.pop()
        stack[-1][1].kids.append(node)
        stack.append((d, node))
    return root


def load_tree_from_dae(path):
    xml = open(path, encoding="utf-8", errors="replace").read()
    vs = re.search(r'<visual_scene\b.*?</visual_scene>', xml, re.S).group(0)
    root = N('root', '', ''); st = [root]
    for mt in re.finditer(r'<node\b([^>]*)>|</node>', vs):
        if mt.group(0) == '</node>':
            if len(st) > 1: st.pop()
            continue
        a = mt.group(1)
        idm = re.search(r'id="([^"]*)"', a); nm = re.search(r'name="([^"]*)"', a)
        nid = idm.group(1) if idm else ""; name = nm.group(1) if nm else ""
        k = 'step' if nid.startswith('step_') else ('part' if nid.startswith('part_') else 'o')
        n = N(k, nid, name); st[-1].kids.append(n); st.append(n)
    mr = next(c for c in root.kids if c.nid == 'model_root')
    return mr


def is_g(n): return n.k == 'step'
def has_gc(n): return any(is_g(c) for c in n.kids)


def own_pieces(node):
    out = []
    for c in node.kids:
        if real_part(c):
            out.append(c.nm)
        elif is_g(c) and not has_gc(c):
            out += [p.nm for p in c.kids if real_part(p)]
    return out


def build(tree_src, dirs_xlsx, out_path, do_flip):
    if tree_src.lower().endswith('.dae'):
        top_parent = load_tree_from_dae(tree_src)
    else:
        top_parent = load_tree_from_scene(tree_src)
    tops = [c for c in top_parent.kids if is_g(c)]

    # carried directions by piece name
    src = load_workbook(dirs_xlsx, data_only=True)['77243']
    hdr = [c.value for c in next(src.iter_rows(max_row=1))]
    ix = {h: i for i, h in enumerate(hdr)}
    dirs = {}
    for r in list(src.iter_rows(values_only=True))[1:]:
        pn = r[ix.get('piece_name')]
        if not pn or pn in EXCLUDE:
            continue
        fly = r[ix.get('fly_direction')]
        sub = r[ix['sub-direction']] if 'sub-direction' in ix else None
        subsub = r[ix['subsub-direction']] if 'subsub-direction' in ix else None
        view = r[ix['viewpoint_direction']] if 'viewpoint_direction' in ix else None
        dirs[pn] = dict(fly=fly, sub=sub, subsub=subsub, view=view)

    navstops = []
    def walk(n, top, chain, defer):
        groups = [c for c in n.kids if is_g(c)]
        if not groups:
            ps = [c.nm for c in n.kids if real_part(c)]
            navstops.append(dict(kind='reveal', node=n.nid, top=top, depth=len(chain) + 1, pieces=ps)); return
        own = any(real_part(c) for c in n.kids) or any(not has_gc(g) for g in groups)
        if not own:
            if len(groups) >= 2:
                built = []
                for g in groups: walk(g, top, chain, built)
                for b in built: navstops.append(b)
                return
            for g in groups: walk(g, top, chain, None)
            return
        d = len(chain) + 1
        for g in groups: walk(g, top, chain + [n.nid], None)
        sl = dict(kind='slide', node=n.nid, top=top, depth=d, pieces=[])
        if defer is not None: defer.append(sl); return
        navstops.append(sl)
    for t in tops:
        walk(t, t.nid, [], None)
    for i, s in enumerate(navstops, 1): s['gs'] = i

    nodemap = {}
    def index(n):
        if is_g(n): nodemap[n.nid] = n
        for c in n.kids: index(c)
    for t in tops: index(t)

    def slide_rep(nn):
        nd = nodemap.get(nn)
        if not nd: return (None, None)
        ops = own_pieces(nd)
        for p in ops:
            d = dirs.get(p)
            if d and (d['sub'] or d['subsub']):
                return (d['sub'] or d['subsub'], d['view'])
        if ops:
            d = dirs.get(ops[0]) or {}
            return (None, d.get('view'))
        return (None, None)

    ARIAL = Font(name='Arial', size=10); BOLD = Font(name='Arial', size=10, bold=True)
    SL = PatternFill('solid', start_color='FCE4D6'); HDR = PatternFill('solid', start_color='DDDDDD')
    wb = Workbook(); ws = wb.active; ws.title = '77243'
    cols = ['global_step', 'kind', 'step', 'node', 'depth', 'piece_name', 'fly_direction', 'viewpoint_direction']
    ws.append(cols)
    nrev = nsl = 0
    for s in navstops:
        if s['kind'] == 'reveal':
            nrev += 1
            for p in s['pieces']:
                d = dirs.get(p)
                fly = flip_dir(d['fly']) if (d and do_flip) else (d['fly'] if d else None)
                ws.append([s['gs'], 'reveal', s['top'], s['node'], s['depth'], p, fly, d['view'] if d else None])
        else:
            nsl += 1
            adir, aview = slide_rep(s['node'])
            if do_flip: adir = flip_dir(adir)
            ws.append([s['gs'], 'slide', s['top'], s['node'], s['depth'], None, adir, aview])
            for c in range(1, len(cols) + 1): ws.cell(ws.max_row, c).fill = SL
    n77 = ws.max_row - 1

    ws2 = wb.create_sheet('steps_185')
    ws2.append(['global_step', 'kind', 'node', 'top_step', 'depth', 'pieces'])
    for s in navstops:
        ws2.append([s['gs'], s['kind'], s['node'], s['top'], s['depth'], ', '.join(s['pieces']) if s['pieces'] else None])
        if s['kind'] == 'slide':
            for c in range(1, 7): ws2.cell(ws2.max_row, c).fill = SL

    ws3 = wb.create_sheet('summary')
    for r in [
        ('hard-car (77243) fly-in - always-wrap + build-then-attach', None), (None, None),
        ('77243 rows', n77), ('total nav stops', len(navstops)),
        ('  - reveal stops', nrev), ('  - slide stops', nsl), (None, None),
        ('excluded pieces', ', '.join(sorted(EXCLUDE))),
        ('flipped fly directions (front<->back, left<->right)?', 'YES' if do_flip else 'no'), (None, None),
        ('LEGEND', None),
        ('global_step', 'full nav sequence incl. slides, build-then-attach order'),
        ('kind', 'reveal = pieces fly in; slide = a submodel attaches (amber)'),
        ('node', 'the step_ node (reveal leaf, or the submodel for a slide)'),
        ('depth', 'reveal: 1=flat / 2=in submodel / 3=in sub-submodel; slide: submodel nesting depth'),
        ('fly_direction', 'reveal = piece fly-in; slide = submodel attach direction (depth gives the level)'),
        ('viewpoint_direction', 'camera view; slide rows take it from the submodel'),
    ]:
        ws3.append(list(r))

    for w in (ws, ws2, ws3):
        for row in w.iter_rows():
            for c in row: c.font = ARIAL
        for cell in w[1]: cell.font = BOLD; cell.fill = HDR
        w.freeze_panes = 'A2'
        for col in w.columns:
            ml = max((len(str(c.value)) for c in col if c.value is not None), default=8)
            w.column_dimensions[col[0].column_letter].width = min(ml + 2, 54)
    wb.save(out_path)
    print(f"wrote {out_path}: {n77} rows, {len(navstops)} nav stops ({nrev} reveal + {nsl} slide), flip={do_flip}")


if __name__ == '__main__':
    a = sys.argv[1:]
    build(a[0], a[1], a[2], len(a) > 3 and a[3].lower() in ('1', 'true', 'flip', 'yes'))
