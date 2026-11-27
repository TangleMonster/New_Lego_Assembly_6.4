# -*- coding: utf-8 -*-
"""Reconcile the matched braille text with the system viewpoint per nav stop.

Frames (derived from RevealOrientation.TargetWorldRotation + Profile_car_hard axis map):
  quarter Left*  : nose=screen-left,  near side=car-left   == braille default tabletop frame
  quarter Right* : nose=screen-right, near side=car-right  -> swap L/R and F/B words
  +flip          : roll 180 about nose-tail axis: near side swaps, up/down swaps, nose side kept
Braille state machine: default; FLIPPED gs50-54 (near=car-right, upside-down, nose=left);
ROTATED gs115-117 (near=car-right, nose=right).
Output: v3 xlsx with corrected column + fix tags + viewpoint-suspect list.
"""
import sys, re, json
sys.stdout = open(sys.stdout.fileno(), mode='w', encoding='utf-8', errors='replace', buffering=1)
from openpyxl import load_workbook
from openpyxl.styles import Font, Alignment, PatternFill

ROOT = r"D:\Unity\Lego_Assembly_6.4"
VP = json.load(open(r"C:\Users\50669\AppData\Local\Temp\viewpoint_new_77243.json", encoding='utf-8'))

FLIPPED_GS = set(range(50, 55))
ROTATED_GS = set(range(115, 118))

ORIENT_SENTENCES = [
    r'Flip your main build upside down[^.]*\.\s*',
    r'Rotate your (?:main )?build 180 degrees\.\s*',
]


def braille_frame(gs):
    if gs in FLIPPED_GS: return ('left', 'R', 'down')   # nose-screen, near side, ud
    if gs in ROTATED_GS: return ('right', 'R', 'up')
    return ('left', 'L', 'up')


def vp_frame(quarter, flip):
    nose = 'left' if quarter.startswith('Left') else 'right'
    near = 'R' if quarter.startswith('Right') else 'L'
    ud = 'up'
    if flip:
        near = 'L' if near == 'R' else 'R'
        ud = 'down'
    return (nose, near, ud)


PROTECT = {
    'in front of you': '\x01', 'upright': '\x02', 'upside down': '\x03',
    'Rotate your part 180 degrees': '\x04', 'rotate your part 180 degrees': '\x05',
}


def swap_words(text, pairs):
    # pairs: list of (a, b) swapped case-insensitively preserving initial capital
    ph = {}
    for i, (a, b) in enumerate(pairs):
        ph[a] = '\x10%d\x11' % (2 * i)
        ph[b] = '\x10%d\x11' % (2 * i + 1)
    def sub_one(t, word, mark):
        return re.sub(r'(?<![A-Za-z])' + re.escape(word) + r'(?![A-Za-z])',
                      mark, t, flags=re.I)
    for a, b in pairs:
        text = sub_one(text, a, ph[a])
        text = sub_one(text, b, ph[b])
    for a, b in pairs:
        text = text.replace(ph[a], b).replace(ph[b], a)
    return text


def fix_case(text):
    # sentence starts lowercase after swaps -> capitalize
    return re.sub(r'(^|[.!]\s+)([a-z])', lambda m: m.group(1) + m.group(2).upper(), text)


def transform(text, lr, fb, ud):
    for k, v in PROTECT.items(): text = text.replace(k, v)
    if fb:
        # phrase-level first
        text = swap_words(text, [('in front of', 'behind')])
        text = swap_words(text, [('front', 'back')])
    if lr:
        text = swap_words(text, [('left', 'right'), ('leftmost', 'rightmost')])
    if ud:
        text = swap_words(text, [('on top of', 'underneath'), ('top', 'bottom'),
                                 ('above', 'below')])
    for k, v in PROTECT.items(): text = text.replace(v, k)
    return fix_case(text)


wb = load_workbook(ROOT + r"\steps_mapping_77243_system_official_braille_v2.xlsx")
ws = wb['mapping']
ARIAL = Font(name='Arial', size=10); BOLD = Font(name='Arial', size=10, bold=True)
WRAP = Alignment(wrap_text=True, vertical='top')
HDR = PatternFill('solid', start_color='DDDDDD'); AMB = PatternFill('solid', start_color='FFF2CC')
ws.cell(1, 11, 'braille_text_viewpoint').font = BOLD; ws.cell(1, 11).fill = HDR
ws.cell(1, 12, 'direction_fix').font = BOLD; ws.cell(1, 12).fill = HDR
suspects = []
stats = {}
for r in range(2, ws.max_row + 1):
    gs = ws.cell(r, 1).value
    node = ws.cell(r, 4).value
    text = ws.cell(r, 10).value or ''
    q, fl = VP.get(node, VP.get('_'.join(node.split('_')[:2]), ('LeftRear', 0)))
    bn, bs, bu = braille_frame(gs)
    vn, vs, vu = vp_frame(q, fl)
    lr, fb, ud = bn != vn, bs != vs, bu != vu
    t = text
    removed = False
    for pat in ORIENT_SENTENCES:
        t2 = re.sub(pat, '', t)
        if t2 != t: removed = True
        t = t2
    t = transform(t, lr, fb, ud).strip()
    tag = '+'.join(x for x, on in (('LR', lr), ('FB', fb), ('UD', ud)) if on) or 'none'
    if removed: tag += ' -orient-cmd'
    stats[tag] = stats.get(tag, 0) + 1
    c = ws.cell(r, 11, t); c.font = ARIAL; c.alignment = WRAP
    c2 = ws.cell(r, 12, tag + f'  [{q}{"+Flip" if fl else ""}]'); c2.font = ARIAL
    if 'back-facing' in t and ws.cell(r, 2).value == 'reveal':
        suspects.append((gs, node, q + ('+Flip' if fl else ''), tag))
        for col in (11, 12): ws.cell(r, col).fill = AMB

ws.column_dimensions['K'].width = 90; ws.column_dimensions['L'].width = 22

ws4 = wb.create_sheet('viewpoint_suspects')
ws4.append(['global_step', 'node', 'viewpoint', 'fix_applied',
            'note: corrected text still places pieces on the FAR (back-facing) side of this view — '
            'either the viewpoint should show the other side, or wording is fine (mirrored pair). Verify in headset.'])
for s in suspects: ws4.append(list(s))
for row in ws4.iter_rows():
    for c in row: c.font = ARIAL
for cell in ws4[1]: cell.font = BOLD; cell.fill = HDR

out = ROOT + r"\steps_mapping_77243_system_official_braille_v3.xlsx"
wb.save(out)
print('saved', out)
print('fix stats:', stats)
print('suspect rows (piece on far side of view):', len(suspects))
for s in suspects: print('  ', s)
