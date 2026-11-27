# -*- coding: utf-8 -*-
"""Three-way mapping table: system step structure (Unity official_steps dae) /
official printed step numbers / Bricks-for-the-Blind text steps.
Output: steps_mapping_77243_system_official_braille.xlsx
"""
import sys, re, json
sys.stdout = open(sys.stdout.fileno(), mode='w', encoding='utf-8', errors='replace', buffering=1)
from openpyxl import Workbook
from openpyxl.styles import Font, PatternFill, Alignment

DAE = r"unity\Assets\Lego_model\car_hard\Lego_77243_car_offical_steps.dae"
BRAILLE = r"C:\Users\50669\AppData\Local\Temp\77243_braille_steps.json"

xml = open(DAE, encoding='utf-8', errors='replace').read()
vs = re.search(r'<visual_scene\b.*?</visual_scene>', xml, re.S).group(0)


class N:
    def __init__(s, nid, nm, k): s.nid = nid; s.nm = nm; s.k = k; s.kids = []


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
mr = next(c for c in root.kids if c.nid == 'model_root')


def is_g(n): return n.k == 'step'
def has_gc(n): return any(is_g(c) for c in n.kids)


navstops = []


def walk(n, top, chain, defer, is_top):
    groups = [c for c in n.kids if is_g(c)]
    direct = [c.nm for c in n.kids if c.k == 'part']
    if not groups:
        navstops.append(dict(kind='reveal', node=n.nid, top=top, pieces=direct)); return
    own = bool(direct) or any(not has_gc(g) for g in groups)
    if not own:
        if len(groups) >= 2:
            built = []
            for g in groups: walk(g, top, chain, built, False)
            for b in built: navstops.append(b)
            return
        for g in groups: walk(g, top, chain, None, False)
        return
    for g in groups: walk(g, top, chain + [n.nid], None, False)
    if direct: navstops.append(dict(kind='reveal', node=n.nid, top=top, pieces=direct))
    if not is_top:
        sl = dict(kind='slide', node=n.nid, top=top, pieces=[])
        if defer is not None: defer.append(sl); return
        navstops.append(sl)


for t in [c for c in mr.kids if is_g(c)]:
    walk(t, t.nid, [], None, True)

tops = {1: '1', 2: '1'}
for n in range(3, 42): tops[n] = str(n - 1)
tops.update({42: '41-47', 43: '48', 44: '49', 45: '50', 46: '51', 47: '53', 48: '54', 49: '55',
             50: '56', 51: '57', 52: '58', 53: '59', 54: '60', 55: '61', 56: '62', 57: '63',
             58: '64', 59: '65', 60: '66', 61: '67', 62: '68', 63: '69-72', 64: '73',
             65: '74-82', 66: '83', 67: '84', 68: '85', 69: '86', 70: '87', 71: '88-101',
             72: '102', 73: '103', 74: '104', 75: '105', 76: '106'})
prefix = {
    'step_42_01_01': '41', 'step_42_01_02': '42', 'step_42_01_03': '43', 'step_42_01_04': '44',
    'step_42_01_05': '45', 'step_42_01_06': '46', 'step_42_01': '47',
    'step_63_01_01': '69', 'step_63_01_02': '69', 'step_63_01_03': '71', 'step_63_01': '70,72',
    'step_65_01_01': '74', 'step_65_01_02': '76', 'step_65_01_03': '77', 'step_65_01_04': '78',
    'step_65_01_05': '79', 'step_65_01_06': '80', 'step_65_01_07': '81', 'step_65_01': '82',
    'step_71_01_01': '88', 'step_71_01_02': '89', 'step_71_01_03': '90', 'step_71_01_04': '91',
    'step_71_01_05': '92', 'step_71_01_06': '93', 'step_71_01_07': '94', 'step_71_01_08': '95',
    'step_71_01_09': '96', 'step_71_01_10': '97', 'step_71_01_11': '98', 'step_71_01_12': '99',
    'step_71_01_13': '100', 'step_71_01': '101',
}


def official_for(node):
    best = None
    for p, v in prefix.items():
        if node == p or node.startswith(p + '_'):
            if best is None or len(p) > len(best[0]): best = (p, v)
    if best: return best[1]
    return tops[int(node.split('_')[1])]


def expand(tok):
    out = []
    for part in tok.split(','):
        part = part.strip()
        if '-' in part:
            a, b = part.split('-'); out += list(range(int(a), int(b) + 1))
        else:
            out.append(int(part))
    return out


# ---- part-id -> short english descriptor (for the piece-alignment column) ----
PARTDESC = {
    '30029': '4x10 car base', '3023': '1x2 plate', '3666': '1x6 plate', '3460': '1x8 plate',
    '3021': '2x3 plate', '3022': '2x2 plate', '3024': '1x1 plate', '3069': '1x2 tile',
    '3070': '1x1 tile', '3070pb370': '1x1 tile (printed)', '1748': '1x2 half-round tile',
    '36841': '1x1 plate w/ downward side stud', '41740': '1x4 tile w/ 2 studs',
    '99780': '1x2 bracket w/ 2 upright side studs', '85943': '1x2 brick w/ axle holes (suspension)',
    '99781': '1x2 inverted bracket', '3705': '4L axle', '6632': 'thin 1x3 lift arm',
    '65509': '2x4 tile w/ 2 studs', '32064': '1x2 technic brick w/ axle hole',
    '17485': '2x2 round brick w/ pin holes', '89678': '3/4 technic pin',
    '54200': '1x1 cheese slope', '65249': 'wheel mount w/ pin', '18986': 'wheel pin (ribbed)',
    '4265c': 'bush/spacer', '93273': '1x4 double curved fender tile',
    '34103': '1x3 plate w/ 2 studs (jumper)', '79491': '2x2 round-corner (macaroni) plate',
    '48336': '1x2 plate w/ side bar', '44861': 'plate w/ upright claw', '87079': '2x4 tile',
    '3386': '1x1 rounded brick w/ side stud', '77844': '3x3 corner plate',
    '29119': '2x2 curved wedge right', '29120': '2x2 curved wedge left',
    '35787': 'pointed wedge tile', '43722': '2x3 wedge plate right', '43723': '2x3 wedge plate left',
    '25269': '1x1 quarter-round tile', '2450': '3x3 cut-corner wedge plate',
    '5414': '1x4 curved fender left', '5415': '1x4 curved fender right',
    '65426': 'wedge/fin left', '65429': 'wedge/fin right', '33909': '2x2 tile w/ 2 studs',
    '35480': '1x2 rounded plate w/ 2 open studs', '24201': '1x2 inverted curved slope',
    '3623': '1x3 plate', '48729b': '1L bar w/ clip', '20482': '1x1 round tile w/ upright bar',
    '6929': 'engine-cover curved slope left', '6930': 'engine-cover curved slope right',
    '23950': '1x3 side panel', '30044': '1x2x3 rounded window frame (halo arch)',
    '47457': '2x2 curved slope w/ 2 studs', '99207': '1x2-2x2 inverted bracket',
    '87087': '1x1 brick w/ side stud', '85984': '1x2 slope 30', '3176': '2x3 plate w/ rounded end',
    '66857': '2x4 rounded tile', '36840': '1x1 plate w/ upright side stud', '4073': '1x1 round plate',
    '4085d': '1x1 plate w/ vertical clip', '3505': 'printed engine-cover wedge left',
    '3504': 'printed engine-cover wedge right', '18744': 'pointed fin/blade w/ 1 stud',
    '3665': '1x2 inverted slope', '11211': '1x2 brick w/ 2 side studs',
    '5264': '1x1 round plate w/ open stud', '15573': '1x2 jumper plate',
    '53118pb02': 'printed steering wheel', '73825': '1x1-1x1 upward bracket',
    '5404': '1x2 curved slope', '99563': '1x2 ingot tile', '49668': '1x1 plate w/ tooth',
    '48183': '3x4 trapezoid plate w/ 1x2 gap', '5520': '2x2 tile w/ rounded side',
    '80179': 'mirror stalk w/ knob', '23443': 'bar holder w/ handle', '75c08': '8L bendable bar/hose',
    'u9053': 'hose coupling', '3710': '1x4 plate', '6806': 'rear wing plane',
    '93061': 'bent bar w/ 2 clips', '64847': 'spoon (T-cam)', '86996': '1x1 brick',
    '6813': 'suspension block w/ axle holes', '3749': '2L axle pin (tan)',
    '24299': '2x2 wedge plate left', '24307': '2x2 wedge plate right',
    '1745': '1x2 rounded plate w/ 1 stud', '11477': '2x1 curved slope',
    '4865b': '1x2x1 panel', '5091': 'curved wedge tile left', '5092': 'curved wedge tile right',
    '5093': 'curved wedge tile left (small)', '5095': 'curved wedge tile right (small)',
    '5404': '1x2 curved slope', '27263': '2x2 facet/cut-corner tile',
    '85861': '1x1 round plate w/ open stud', '6801': 'printed nose cone',
    '105162pb03': 'front tire (printed)', '110100pb02': 'rear wide tire (printed)',
    '4740pb032': '2x2 dish hub cover (printed)',
}


def piece_align(pieces):
    lines = []
    for p in pieces:
        pid = p.split('_')[0]
        color = p.split('_')[1] if '_' in p else ''
        desc = PARTDESC.get(pid, '?')
        lines.append('%s = %s %s' % (p, color.lower(), desc))
    return '\n'.join(lines) if lines else None


STICKER_PURE = 'skip this step'


def strip_sticker(text):
    text = re.sub(r'\s+with (a|2|two) stickers?\b', '', text, flags=re.I)
    text = re.sub(r'\s+and a sticker\b', '', text, flags=re.I)
    sentences = re.split(r'(?<=[.!])\s+', text)
    kept = [x for x in sentences if 'sticker' not in x.lower()]
    return ' '.join(kept).strip() or text


bd = json.load(open(BRAILLE, encoding='utf-8'))
border0 = bd['order']; bsteps0 = bd['steps']
# drop pure sticker entries, clean the rest
border = []
bsteps = {}
dropped_sticker = []
for k in border0:
    t = bsteps0[k]
    if t.lstrip().lower().startswith(STICKER_PURE):
        dropped_sticker.append(k); continue
    border.append(k); bsteps[k] = strip_sticker(t)
by_major = {}
for k in border:
    by_major.setdefault(int(k.split('.')[0]), []).append(k)
b_over = {11: [12], 12: [11], 53: [52], 54: [53, 54]}


def braille_keys(print_majors):
    keys = []
    for m in print_majors:
        for bm in b_over.get(m, [m]):
            keys += by_major.get(bm, [])
    seen = set(); out = []
    for k in keys:
        if k not in seen: seen.add(k); out.append(k)
    return out


ARIAL = Font(name='Arial', size=10); BOLD = Font(name='Arial', size=10, bold=True)
SL = PatternFill('solid', start_color='FCE4D6'); HDR = PatternFill('solid', start_color='DDDDDD')
WRAP = Alignment(wrap_text=True, vertical='top')
wb = Workbook(); ws = wb.active; ws.title = 'mapping'
cols = ['global_step', 'kind', 'system_top', 'system_node', 'pieces', 'piece_alignment',
        'official_step', 'braille_step', 'braille_text']
ws.append(cols)
emitted = set()
for i, s in enumerate(navstops, 1):
    off = official_for(s['node'])
    majors = expand(off)
    bkeys = braille_keys(majors)
    fresh = [k for k in bkeys if k not in emitted]
    if fresh:
        btxt = '\n'.join('[%s] %s' % (k, bsteps[k]) for k in fresh)
        emitted.update(fresh)
    else:
        btxt = '(see above)'
    ws.append([i, s['kind'], s['top'], s['node'], ', '.join(s['pieces']) or None,
               piece_align(s['pieces']), off, ', '.join(bkeys) or None, btxt])
    ws.cell(ws.max_row, 6).alignment = WRAP
    ws.cell(ws.max_row, 9).alignment = WRAP
    if s['kind'] == 'slide':
        for c in range(1, len(cols) + 1): ws.cell(ws.max_row, c).fill = SL
left = [k for k in border if k not in emitted]

ws2 = wb.create_sheet('braille_raw')
ws2.append(['braille_step', 'text'])
for k in border:
    ws2.append([k, bsteps[k]]); ws2.cell(ws2.max_row, 2).alignment = WRAP

notes = [
    'Three-way mapping: system structure (Unity official_steps dae) / official printed steps / Bricks-for-the-Blind text steps',
    '',
    'Numbering quirks handled:',
    '1. Printed 11/12 vs braille 11/12 are content-SWAPPED: braille 11.x = gearbox sub (printed 12), braille 12 = axle insert (printed 11). Aligned by content.',
    '2. Printed skips number 52 (left-sidepod attach page is unnumbered); braille numbers the RIGHT sidepod as 52, and splits printed 54 into braille 53/54. Re-synced at 55.',
    '3. system step_01 + step_02 = printed 1 (Studio requires the first piece as its own step).',
    '4. ALL sticker content removed: pure sticker braille sub-steps dropped, inline sticker phrases stripped, printed sticker-only step 75 removed from the mapping. Printed 70/72 (no-part halo actions) folded into the step_63_01 slide row.',
    '5. Printed submodel-attach steps (47/82/101...) map to system SLIDE rows (amber).',
    '6. Minifigure steps (printed p7, braille unnumbered preamble) are outside the system model, not listed.',
    '7. Braille entries not consumed by any row: ' + (', '.join(left) if left else 'none'),
    '8. Dropped pure-sticker braille entries: ' + ', '.join(dropped_sticker),
    '9. piece_alignment column: system piece name = color + shape descriptor, to cross-read against the braille wording.',
]
ws3 = wb.create_sheet('notes')
for r in notes: ws3.append([r])

for w in (wb['mapping'], ws2, ws3):
    for row in w.iter_rows():
        for c in row:
            if c.font is None or not c.font.bold: c.font = ARIAL
    for cell in w[1]: cell.font = BOLD; cell.fill = HDR
    w.freeze_panes = 'A2'
ws.column_dimensions['E'].width = 34; ws.column_dimensions['F'].width = 42; ws.column_dimensions['I'].width = 90
for col, wd in (('A', 6), ('B', 7), ('C', 11), ('D', 22), ('G', 12), ('H', 22)):
    ws.column_dimensions[col].width = wd
ws2.column_dimensions['B'].width = 110; ws2.column_dimensions['A'].width = 12
out = 'steps_mapping_77243_system_official_braille.xlsx'
wb.save(out)
print('saved', out, 'rows:', ws.max_row - 1, 'braille entries:', len(border), 'unconsumed:', left)
