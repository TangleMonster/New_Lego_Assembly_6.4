"""
Generate review sheets for the NEW official-steps 77243 structure:
  - flyin_77243_official_steps.xlsx    (kind | node | piece_name | fly_direction ...)
  - viewpoint_77243_official_steps.xlsx (node | viewpoint_direction | pitch | yaw | manual)

Values are carried from the UNITY-side assets (FlyInConfig_HardCar77234.asset /
ViewpointConfig_viewpoint_77243.asset) — Unity wins over the local txt files; a 'diff'
sheet lists every Unity-vs-local mismatch.

RED rows = manual fill/review needed:
  fly-in : piece whose nesting depth-class changed (flat <-> sub <-> subsub), or a slide
           whose submodel piece-set has no exact old counterpart (new sub).
  viewpoint: nav-stop node whose piece-set has no exact old counterpart (carried value,
           if any, is a subset-match suggestion).

Usage: python gen_newstruct_77243.py <new.dae>
"""
import re, sys, io
sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="replace")
from openpyxl import Workbook
from openpyxl.styles import Font, PatternFill

ROOT = r"D:\Unity\Lego_Assembly_6.4"
FLY_ASSET = ROOT + r"\unity\Assets\Settings\Config\FlyInConfig\FlyInConfig_HardCar77234.asset"
VIEW_ASSET = ROOT + r"\unity\Assets\Settings\Config\ViewpointConfig\ViewpointConfig_viewpoint_77243.asset"
STEPS_TXT = ROOT + r"\unity\Assets\Settings\Config\steps_data_77234.txt"
VIEW_TXT = ROOT + r"\unity\Assets\Settings\Config\viewpoint_77243.txt"

EXCLUDE = {'75c08_Black', 'u9053'}
DIR_NAMES = ['top', 'bottom', 'left', 'right', 'front', 'back', 'custom']
QUARTER_NAMES = ['RightFront', 'RightRear', 'LeftFront', 'LeftRear']


# ---------- unity asset parsing ----------
def parse_fly_asset(path):
    txt = open(path, encoding='utf-8').read()
    pieces, groups = {}, {}
    for key, store in (('pieceName', pieces), ('groupName', groups)):
        for m in re.finditer(r'- ' + key + r': (.+?)\n\s+direction: (\d+)', txt):
            store[m.group(1).strip()] = DIR_NAMES[int(m.group(2))]
    return pieces, groups


def parse_view_asset(path):
    txt = open(path, encoding='utf-8').read()
    out = {}
    for m in re.finditer(
            r'- node: (.+?)\n\s+quarter: (\d+)\n\s+flip: (\d+)\n\s+pitchOffsetDeg: (\S+)\n\s+yawOffsetDeg: (\S+)\n\s+manualOverride: (\d+)',
            txt):
        out[m.group(1).strip()] = dict(
            quarter=int(m.group(2)), flip=int(m.group(3)),
            pitch=float(m.group(4)), yaw=float(m.group(5)), manual=int(m.group(6)))
    return out


def view_token(e):
    return QUARTER_NAMES[e['quarter']] + ('+Flip' if e['flip'] else '')


# ---------- local txt parsing ----------
def parse_steps_txt(path):
    piece_dir, slide_dir, piece_node = {}, {}, {}
    for line in open(path, encoding='utf-8'):
        f = line.rstrip('\n').split('\t')
        if len(f) < 4 or f[0] == 'kind':
            continue
        kind, node, piece, d = f[0], f[1], f[2], f[3]
        if kind == 'reveal':
            piece_dir[piece] = d
            piece_node[piece] = node
        elif kind == 'slide':
            slide_dir[node] = d
    return piece_dir, slide_dir, piece_node


def parse_view_txt(path):
    out = {}
    for line in open(path, encoding='utf-8'):
        f = line.rstrip('\n').split('\t')
        if len(f) >= 2 and f[0] != 'node':
            out[f[0]] = f[1]
    return out


# ---------- new tree ----------
class N:
    def __init__(s, nid, nm, k):
        s.nid = nid; s.nm = nm; s.k = k; s.kids = []


def load_tree_from_dae(path):
    xml = open(path, encoding='utf-8', errors='replace').read()
    vs = re.search(r'<visual_scene\b.*?</visual_scene>', xml, re.S).group(0)
    root = N('', '', 'root'); st = [root]
    for mt in re.finditer(r'<node\b([^>]*)>|</node>', vs):
        if mt.group(0) == '</node>':
            if len(st) > 1: st.pop()
            continue
        a = mt.group(1)
        nid = (re.search(r'id="([^"]*)"', a) or [None, ''])[1]
        nm = (re.search(r'name="([^"]*)"', a) or [None, ''])[1]
        k = 'step' if nid.startswith('step_') else ('part' if nid.startswith('part_') else 'o')
        n = N(nid, nm, k); st[-1].kids.append(n); st.append(n)
    return next(c for c in root.kids if c.nid == 'model_root')


def is_g(n): return n.k == 'step'
def has_gc(n): return any(is_g(c) for c in n.kids)
def real_part(c):
    # keep underscore-prefixed flexible parts (the rope HAS a fly direction in the old data);
    # only drop the truly inert hose geometry in EXCLUDE.
    return c.k == 'part' and c.nm not in EXCLUDE


def collect_navstops(mr):
    """gen_flyin.py walk + fix: a node with BOTH direct parts and subgroups emits a reveal
    stop for its direct parts (after its subgroup slides); a TOP node never slides."""
    navstops = []

    def walk(n, top, chain, defer, is_top):
        groups = [c for c in n.kids if is_g(c)]
        direct = [c.nm for c in n.kids if real_part(c)]
        if not groups:
            navstops.append(dict(kind='reveal', node=n.nid, top=top, depth=len(chain) + 1, pieces=direct))
            return
        own = bool(direct) or any(not has_gc(g) for g in groups)
        if not own:
            if len(groups) >= 2:
                built = []
                for g in groups: walk(g, top, chain, built, False)
                for b in built: navstops.append(b)
                return
            for g in groups: walk(g, top, chain, None, False)
            return
        d = len(chain) + 1
        for g in groups: walk(g, top, chain + [n.nid], None, False)
        if direct:  # mixed node: its own parts reveal after the subgroup attaches
            navstops.append(dict(kind='reveal', node=n.nid, top=top, depth=d, pieces=direct))
        if not is_top:
            sl = dict(kind='slide', node=n.nid, top=top, depth=d, pieces=[])
            if defer is not None: defer.append(sl); return
            navstops.append(sl)

    for t in [c for c in mr.kids if is_g(c)]:
        walk(t, t.nid, [], None, True)
    for i, s in enumerate(navstops, 1): s['gs'] = i
    return navstops


def descendant_pieces(n):
    out = []
    for c in n.kids:
        if real_part(c): out.append(c.nm)
        elif is_g(c): out += descendant_pieces(c)
    return out


def seg_depth(node):  # step_11 -> 1, step_18_01 -> 2, step_18_01_01 -> 3 ...
    return len(node.split('_')) - 1


def main(dae_path):
    u_piece, u_group = parse_fly_asset(FLY_ASSET)
    u_view = parse_view_asset(VIEW_ASSET)
    l_piece, l_slide, l_piece_node = parse_steps_txt(STEPS_TXT)
    l_view = parse_view_txt(VIEW_TXT)

    # ----- unity vs local diffs (unity wins) -----
    fly_diffs = []
    for p, ld in l_piece.items():
        ud = u_piece.get(p)
        if ud is not None and ud != ld:
            fly_diffs.append(('piece', p, ud, ld))
    for g, ld in l_slide.items():
        ud = u_group.get(g)
        if ud is not None and ud != ld:
            fly_diffs.append(('slide', g, ud, ld))
    view_diffs = []
    for node, lv in l_view.items():
        e = u_view.get(node)
        if e and view_token(e).lower() != lv.replace(' ', '').lower():
            view_diffs.append((node, view_token(e), lv))
    tweaked = [(n, e) for n, e in u_view.items() if e['manual'] or e['pitch'] or e['yaw']]

    # ----- old structure indexes (from local txt node names; values from unity) -----
    old_leaf_sets = {}   # old leaf node -> frozenset(pieces)
    for p, node in l_piece_node.items():
        old_leaf_sets.setdefault(node, set()).add(p)
    old_group_sets = {}  # old group node -> frozenset(descendant pieces)
    for g in set(l_slide) | {n for n in u_view if n not in old_leaf_sets}:
        s = {p for p, nd in l_piece_node.items() if nd == g or nd.startswith(g + '_')}
        if s: old_group_sets[g] = s
    old_set_to_leaf = {frozenset(v): k for k, v in old_leaf_sets.items()}
    old_set_to_group = {frozenset(v): k for k, v in old_group_sets.items()}
    old_piece_depth = {p: seg_depth(nd) for p, nd in l_piece_node.items()}

    # ----- new tree -----
    mr = load_tree_from_dae(dae_path)
    navstops = collect_navstops(mr)
    nodemap = {}
    def index(n):
        if is_g(n): nodemap[n.nid] = n
        for c in n.kids: index(c)
    index(mr)

    dropped = set(l_piece) - {p for s in navstops for p in s.get('pieces', [])}
    got = {p for s in navstops for p in s.get('pieces', [])}

    ARIAL = Font(name='Arial', size=10); BOLD = Font(name='Arial', size=10, bold=True)
    RED = PatternFill('solid', start_color='FFC7CE'); REDF = Font(name='Arial', size=10, color='9C0006', bold=True)
    SL = PatternFill('solid', start_color='FCE4D6'); HDR = PatternFill('solid', start_color='DDDDDD')

    def style(ws):
        for row in ws.iter_rows():
            for c in row:
                if c.font is None or not c.font.bold: c.font = ARIAL
        for cell in ws[1]: cell.font = BOLD; cell.fill = HDR
        ws.freeze_panes = 'A2'
        for col in ws.columns:
            ml = max((len(str(c.value)) for c in col if c.value is not None), default=8)
            ws.column_dimensions[col[0].column_letter].width = min(ml + 2, 54)

    def mark_red(ws, r, ncols):
        for c in range(1, ncols + 1):
            ws.cell(r, c).fill = RED
            ws.cell(r, c).font = REDF

    # ============ FLY-IN workbook ============
    wb = Workbook(); ws = wb.active; ws.title = '77243'
    cols = ['global_step', 'kind', 'step', 'node', 'depth', 'piece_name', 'fly_direction', 'note']
    ws.append(cols)
    n_red = 0
    for s in navstops:
        if s['kind'] == 'reveal':
            for p in s['pieces']:
                d = u_piece.get(p, l_piece.get(p))
                nd = seg_depth(s['node'])
                od = old_piece_depth.get(p)
                note = None; red = False
                if d is None:
                    note = 'NEW piece - fill direction'; red = True
                elif od is not None and od != nd:
                    note = f'depth changed {od}->{nd} - verify'; red = True
                ws.append([s['gs'], 'reveal', s['top'], s['node'], nd, p, d, note])
                if red: mark_red(ws, ws.max_row, len(cols)); n_red += 1
        else:
            newset = frozenset(x for x in descendant_pieces(nodemap[s['node']]))
            old_g = old_set_to_group.get(newset)
            d = u_group.get(old_g, l_slide.get(old_g)) if old_g else None
            note = None; red = False
            if old_g is None:
                note = 'NEW sub - fill attach direction'; red = True
            elif d is None:
                note = f'= old {old_g}, no direction stored - fill'; red = True
            else:
                note = f'= old {old_g}'
            ws.append([s['gs'], 'slide', s['top'], s['node'], seg_depth(s['node']), None, d, note])
            if red: mark_red(ws, ws.max_row, len(cols)); n_red += 1
            else:
                for c in range(1, len(cols) + 1): ws.cell(ws.max_row, c).fill = SL
    fly_red = n_red

    ws2 = wb.create_sheet('diff_unity_vs_local')
    ws2.append(['kind', 'key', 'UNITY (used)', 'local txt'])
    for r in fly_diffs: ws2.append(list(r))
    if not fly_diffs: ws2.append(['(no differences)', None, None, None])

    ws3 = wb.create_sheet('summary')
    for r in [('new-structure fly-in review sheet (official-steps dae)', None),
              ('nav stops', len(navstops)),
              ('reveal rows', sum(1 for s in navstops if s['kind'] == 'reveal')),
              ('slide rows', sum(1 for s in navstops if s['kind'] == 'slide')),
              ('RED rows (manual fill/verify)', fly_red),
              ('unity-vs-local fly diffs (unity used)', len(fly_diffs)),
              ('pieces in old data not in new tree', ', '.join(sorted(dropped)) or 'none'),
              ('excluded pieces', ', '.join(sorted(EXCLUDE)))]:
        ws3.append(list(r))
    for w in (ws, ws2, ws3): style(w)
    fly_out = ROOT + r"\data\step_tables\flyin_77243_official_steps.xlsx"
    wb.save(fly_out)

    # ============ VIEWPOINT workbook ============
    wb = Workbook(); ws = wb.active; ws.title = 'viewpoint_77243'
    cols = ['global_step', 'kind', 'node', 'viewpoint_direction', 'pitchOffsetDeg', 'yawOffsetDeg', 'manualOverride', 'note']
    ws.append(cols)
    n_red = 0
    for s in navstops:
        node = s['node']
        newset = frozenset(s['pieces']) if s['kind'] == 'reveal' else frozenset(descendant_pieces(nodemap[node]))
        old_node = old_set_to_leaf.get(newset) or old_set_to_group.get(newset)
        note = None; red = False; tok = pitch = yaw = man = None
        if old_node and old_node in u_view:
            e = u_view[old_node]
            tok, pitch, yaw, man = view_token(e), e['pitch'], e['yaw'], e['manual']
            note = f'= old {old_node}' + (' (tweaked)' if (e['manual'] or e['pitch'] or e['yaw']) else '')
        else:
            # subset suggestion: smallest old node whose set contains newset
            cand = [(k, v) for k, v in list(old_leaf_sets.items()) + list(old_group_sets.items()) if newset <= set(v)]
            if cand:
                cand.sort(key=lambda kv: len(kv[1]))
                on = cand[0][0]
                if on in u_view:
                    e = u_view[on]
                    tok, pitch, yaw, man = view_token(e), e['pitch'], e['yaw'], e['manual']
                note = f'ADJUSTED - suggestion from old {on}, verify'
            else:
                note = 'NEW - fill viewpoint'
            red = True
        ws.append([s['gs'], s['kind'], node, tok, pitch, yaw, man, note])
        if red: mark_red(ws, ws.max_row, len(cols)); n_red += 1
        elif s['kind'] == 'slide':
            for c in range(1, len(cols) + 1): ws.cell(ws.max_row, c).fill = SL
    view_red = n_red

    ws2 = wb.create_sheet('diff_unity_vs_local')
    ws2.append(['node', 'UNITY (used)', 'local txt'])
    for r in view_diffs: ws2.append(list(r))
    if not view_diffs: ws2.append(['(no token differences)', None, None])
    ws2.append([None, None, None])
    ws2.append(['nodes with unity-only tweaks (manualOverride/pitch/yaw)', None, None])
    for n, e in tweaked:
        ws2.append([n, view_token(e), f"pitch={e['pitch']} yaw={e['yaw']} manual={e['manual']}"])

    ws3 = wb.create_sheet('summary')
    for r in [('new-structure viewpoint review sheet (official-steps dae)', None),
              ('rows (nav stops)', len(navstops)),
              ('RED rows (manual fill/verify)', view_red),
              ('unity-vs-local viewpoint diffs (unity used)', len(view_diffs)),
              ('unity-tweaked nodes carried', len(tweaked))]:
        ws3.append(list(r))
    for w in (ws, ws2, ws3): style(w)
    view_out = ROOT + r"\data\step_tables\viewpoint_77243_official_steps.xlsx"
    wb.save(view_out)

    print(f"fly-in : {fly_out}  ({len(navstops)} stops, {fly_red} red)")
    print(f"viewpoint: {view_out}  ({len(navstops)} rows, {view_red} red)")
    print(f"fly unity-vs-local diffs: {len(fly_diffs)}")
    for r in fly_diffs: print('  ', r)
    print(f"view unity-vs-local diffs: {len(view_diffs)}")
    for r in view_diffs: print('  ', r)
    print(f"unity-tweaked viewpoint nodes: {len(tweaked)}")
    for n, e in tweaked: print('  ', n, view_token(e), e)
    print('pieces missing from new tree:', dropped or 'none')
    missing_dir = [p for s in navstops if s['kind'] == 'reveal' for p in s['pieces'] if p not in u_piece]
    print('pieces without unity direction:', missing_dir or 'none')


if __name__ == '__main__':
    main(sys.argv[1])
