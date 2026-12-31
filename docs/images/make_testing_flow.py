"""Draws the testing-flow diagrams used in the READMEs, from one list of steps.

Usage: python3 docs/images/make_testing_flow.py

Writes docs/images/testing-flow-detailed.png (what each step is responsible for, root Readme.md),
docs/images/testing-flow-overview.png (mind map) and docs/images/testing-flow-lanes.png (swimlanes), both in
docs/testing/README.md. The steps come from STEPS below, so a changed step changes every picture; the detailed picture
adds DUTIES, which sum up the agent definitions, docs/testing/README.md and QUALITY_GATES.md.
Needs Chrome, Chromium or Microsoft Edge to turn the generated HTML into PNG (headless, no network).
"""
import html
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent

# Who acts at a step: the colour, and the lane in the swimlane picture.
AI, PERSON, CI, NEUTRAL = "ai", "person", "ci", "neutral"
STYLE = {  # fill, stroke, title colour, text colour
    AI: ("#EEEDFE", "#534AB7", "#26215C", "#3C3489"),
    PERSON: ("#E1F5EE", "#0F6E56", "#04342C", "#085041"),
    CI: ("#FAECE7", "#993C1D", "#4A1B0C", "#712B13"),
    NEUTRAL: ("#F1EFE8", "#5F5E5A", "#2C2C2A", "#444441"),
}

# The single source of truth for every picture: (who, lane, title, two-line detail, one-line summary).
STEPS = [
    (NEUTRAL, PERSON, "Input", ("New requirement, code change, new endpoint", "or reported finding"),
     "Requirement, change, endpoint or finding"),
    (AI, AI, "Analyse · qa-analyst", ("Proposes acceptance criteria and risks;", "re-checks earlier decisions"),
     "Proposes acceptance criteria and risks"),
    (PERSON, PERSON, "Decide · product & test owner", ("Confirm expected behaviour and risk ratings;", "no code while a blocking question is open"),
     "Confirm expected behaviour and risk ratings"),
    (AI, AI, "Design tests · qa-test-designer", ("Selects the lowest effective test level; Gherkin", "wording is accepted before its step code"),
     "Gherkin wording is accepted before its code"),
    (PERSON, PERSON, "Implement · developer", ("Writes code and tests linked to risk IDs;", "runs the local checks (scripts/verify.sh)"),
     "Code, risk-linked tests and local checks"),
    (AI, AI, "Review · qa-reviewer", ("Reviews test quality and security coverage;", "checks the evidence that new tests can fail"),
     "Reviews test quality and security coverage"),
    (CI, CI, "Pull request gates · CI", ("Build, tests, risk coverage, security, mutation;", "reports changed tests that detect less"),
     "Required checks and changed-test report"),
    (PERSON, PERSON, "Merge · code owner", ("Reviews the change and its evidence; merges", "when all required checks pass"),
     "Merges when all required checks pass"),
    (PERSON, PERSON, "Covered · test owner", ("Confirms the risk status from test evidence;", "G4 then protects the linked tests"),
     "Confirms the risk status from test evidence"),
    (CI, CI, "Monitor · CI", ("Nightly mutation, end-to-end and flaky-test runs;", "weekly CodeQL and dependency updates"),
     "Nightly test runs, weekly security scan"),
]
# The detailed picture: what each step is responsible for, in the order of STEPS. "# " starts a group heading.
DUTIES = [
    # 1 Input
    ("New requirement", "Change to existing behaviour", "New or changed endpoint", "Defect or audit finding",
     "Failed CI or nightly run", "Code fault that no test detected (surviving mutant)", "Open risk in the register"),
    # 2 Analyse
    ("Propose acceptance criteria", "Identify gaps and contradictions in documents and code",
     "Check interactions with existing features", "Propose risks and ratings",
     "Identify security gaps: roles, ownership, data exposure", "Describe abuse cases for Critical and High risks",
     "Raise questions with options and consequences", "State assumptions and areas not covered",
     "List exclusions and who they affect", "Draft risk register updates", "Re-check earlier decisions"),
    # 3 Decide
    ("Confirm or correct the acceptance criteria", "Answer blocking questions", "Set risk ratings",
     "Accept a risk with a reason and an end date or condition", "Confirm or reject assumptions"),
    # 4 Design tests
    ("Select the lowest effective test level and justify it", "Specify identity, steps and expected result",
     "State what each test proves", "Link each test to a risk and a business scenario",
     "Cover negative cases and boundary values", "Check the exact status and the stored data",
     "Define the fault each test must detect", "Rule out false passes",
     "Cover surviving mutants and reproduce failures", "Draft Gherkin and test code on request",
     "Submit Gherkin wording to the product owner before step code is written",
     "Return undecided cases to step 3", "List risks left for later, with reasons"),
    # 5 Implement
    ("Ask instead of assuming", "Work on a feature branch", "Link each test to a risk ID",
     "Confirm that each new test can fail", "Never weaken a test to make it pass", "Run builds, tests and gate scripts",
     "Pass agent output on in full", "Check user-facing changes in a real browser",
     "Update the documentation after the review", "Complete the PR template", "Report failures and skipped steps",
     "Request a status decision for each resolved risk"),
    # 6 Review
    ("# Change review", "Removed, skipped or weakened tests", "Missing risk and scenario links",
     "Access changes without security tests", "New endpoints missing from the access matrix",
     "Architecture rule violations", "Affected risks without a test or status", "Test independence and determinism",
     "Changed lines without an effective test", "API contract and frontend mocks",
     "Suppressed warnings without a reason", "Assertion rules and evidence that tests can fail",
     "Gherkin scenarios that are unclear without the code",
     "# Failure analysis", "Product, test or environment defect", "Likely causes and one next step",
     "# Agent output validation", "Citations, scope and mandatory rules"),
    # 7 Pull request gates
    ("# Gates", "G1 Build, lint and package audit", "G2 Unit and component tests", "G3 API tests and API contract",
     "G4 Risk coverage, test rules, documents and configuration", "G5 No unexplained skipped tests", "G6 Secret scan",
     "G7 End-to-end tests", "G8 Completed PR template", "G9 Mutation testing of changed code",
     "G10 Static analysis (CodeQL)",
     "# Report only, does not block", "Faults that changed C# tests no longer detect"),
    # 8 Merge
    ("Review the code changes", "Review screenshots and findings from the browser check",
     "Verify the PR template answers (G8)", "Approve or reject mutation testing exceptions",
     "Review the changed-test report", "Merge, or request changes"),
    # 9 Covered
    ("Review the evidence that the test can fail", "Set the status to Covered or Closed, or accept the risk",
     "Record the decision before the merge", "Keep partly resolved risks open"),
    # 10 Monitor
    ("# Nightly", "Mutation testing of the full scope", "Tests that detected no fault", "End-to-end tests",
     "Repeated runs to detect flaky tests", "Randomised test order", "Property tests with a new seed",
     "Automatic issue for a failed run", "# Weekly", "Static analysis (CodeQL)", "Dependency updates (Dependabot)"),
]
# Who acts, where the detailed picture says more than the title in STEPS.
ACTORS = {"": "what starts the flow", "developer": "a person, or AI working for one"}
LOOP_NOTE = "A failure in step 7 or 10 returns to step 2"
TITLE = "Hospital Management: how a change is tested"

CSS = """html,body{margin:0;background:#fff}body{font-family:"Segoe UI","Helvetica Neue",Arial,sans-serif}
.h{font-size:26px;font-weight:600;fill:#2C2C2A}.sub{font-size:15px;fill:#5F5E5A}
.lane{font-size:19px;font-weight:600}.ls{font-size:14px}.lg{font-size:15px;fill:#444441}
.t{font-size:16px;font-weight:600}.tb{font-size:19px;font-weight:600}.s{font-size:14px}.sb{font-size:15px}
.n{font-size:14px;font-weight:700;fill:#fff}.nb{font-size:16px;font-weight:700;fill:#fff}
.loop{font-size:14px;fill:#A32D2D;font-style:italic}"""
ARROW = ('<defs><marker id="a" viewBox="0 0 10 10" refX="8" refY="5" markerWidth="7" markerHeight="7" '
         'orient="auto-start-reverse"><path d="M1 1L9 5L1 9z" fill="context-stroke"/></marker></defs>')


def page(width, height, svg):
    return (f'<!doctype html><html lang="en"><head><meta charset="utf-8"><title>Testing flow</title>'
            f'<style>{CSS}body{{width:{width}px;height:{height}px}}</style></head><body>'
            f'<svg width="{width}" height="{height}" viewBox="0 0 {width} {height}" xmlns="http://www.w3.org/2000/svg">'
            f'{ARROW}<rect width="{width}" height="{height}" fill="#fff"/>{svg}</svg></body></html>')


def legend(y, x0):
    items = [(AI, "AI agent (advises only)", 230), (PERSON, "Person decides", 170), (CI, "Automated, no AI", 180)]
    out, x = [], x0
    for who, text, step in items:
        fill, stroke, _, _ = STYLE[who]
        out.append(f'<rect x="{x}" y="{y - 13}" width="16" height="16" rx="3" fill="{fill}" stroke="{stroke}"/>'
                   f'<text x="{x + 24}" y="{y}" class="lg">{text}</text>')
        x += step
    out.append(f'<text x="{x}" y="{y}" class="lg">↻ {LOOP_NOTE}</text>')
    return "".join(out)


def overview():
    """Mind map: the steps around one centre, 1–5 on the left and 6–10 on the right."""
    w, h, bw, bh = 1400, 900, 420, 110
    cx0, cx1, cy = 575, 825, 465
    out = [f'<text x="{w // 2}" y="44" text-anchor="middle" class="h">{TITLE}</text>',
           f'<text x="{w // 2}" y="72" text-anchor="middle" class="sub">Read 1 → 5 on the left, then 6 → 10 on the right</text>']
    boxes = []
    for i, (who, _, title, detail, _) in enumerate(STEPS):
        left = i < 5
        x = 50 if left else 930
        y = 100 + (i % 5) * 155
        my = y + bh // 2
        if left:
            out.append(f'<path d="M{cx0} {cy} C {cx0 - 70} {cy} {cx0 - 70} {my} {x + bw} {my}" fill="none" '
                       'stroke="#B4B2A9" stroke-width="2"/>')
        else:
            out.append(f'<path d="M{cx1} {cy} C {cx1 + 70} {cy} {cx1 + 70} {my} {x} {my}" fill="none" '
                       'stroke="#B4B2A9" stroke-width="2"/>')
        fill, stroke, tcol, scol = STYLE[who]
        boxes.append(f'<rect x="{x}" y="{y}" width="{bw}" height="{bh}" rx="12" fill="{fill}" stroke="{stroke}" stroke-width="1.5"/>'
                     f'<circle cx="{x + 36}" cy="{y + 35}" r="17" fill="{stroke}"/>'
                     f'<text x="{x + 36}" y="{y + 41}" text-anchor="middle" class="nb">{i + 1}</text>'
                     f'<text x="{x + 65}" y="{y + 42}" class="tb" fill="{tcol}">{title}</text>'
                     f'<text x="{x + 22}" y="{y + 74}" class="sb" fill="{scol}">{detail[0]}</text>'
                     f'<text x="{x + 22}" y="{y + 95}" class="sb" fill="{scol}">{detail[1]}</text>')
    fill, stroke, tcol, scol = STYLE[NEUTRAL]
    out += boxes
    out.append(f'<rect x="{cx0}" y="{cy - 45}" width="{cx1 - cx0}" height="90" rx="14" fill="{fill}" stroke="{stroke}" stroke-width="1.5"/>'
               f'<text x="{w // 2}" y="{cy - 6}" text-anchor="middle" class="tb" fill="{tcol}">Testing flow</text>'
               f'<text x="{w // 2}" y="{cy + 20}" text-anchor="middle" class="sb" fill="{scol}">risk-based, human in the loop</text>')
    out.append(legend(871, 300))
    return w, h, "".join(out)


def lanes():
    """Swimlanes: AI agents, people and CI as columns; the steps from top to bottom with arrows."""
    w, h, lane_w, bw, bh, row, top0 = 1240, 1060, 360, 330, 62, 84, 175
    lane_x = {AI: 40, PERSON: 420, CI: 800}
    lane_text = {AI: ("AI agents", "advise only"), PERSON: ("People", "decide and merge"), CI: ("CI", "automated, no AI")}
    loop_x = 1195

    def bx(lane):
        return lane_x[lane] + (lane_w - bw) // 2

    def top(i):
        return top0 + i * row

    out = [f'<text x="{w // 2}" y="46" text-anchor="middle" class="h">{TITLE}</text>',
           f'<text x="{w // 2}" y="76" text-anchor="middle" class="sub">Follow the numbers from top to bottom; '
           'the lane shows who acts at each step</text>']
    for lane, x in lane_x.items():
        fill, stroke, tcol, scol = STYLE[lane]
        name, sub = lane_text[lane]
        out.append(f'<rect x="{x}" y="100" width="{lane_w}" height="{top(len(STEPS)) - 100}" rx="14" fill="{fill}" '
                   f'fill-opacity="0.45" stroke="{stroke}" stroke-opacity="0.35"/>'
                   f'<text x="{x + lane_w // 2}" y="132" text-anchor="middle" class="lane" fill="{tcol}">{name}</text>'
                   f'<text x="{x + lane_w // 2}" y="154" text-anchor="middle" class="ls" fill="{scol}">{sub}</text>')
    for i in range(len(STEPS) - 1):
        a, b = STEPS[i][1], STEPS[i + 1][1]
        ax, bxx = bx(a) + bw // 2, bx(b) + bw // 2
        y0, y1 = top(i) + bh, top(i + 1) - 2
        ym = top(i) + bh + (row - bh) // 2
        d = f"M{ax} {y0} L{bxx} {y1}" if a == b else f"M{ax} {y0} L{ax} {ym} L{bxx} {ym} L{bxx} {y1}"
        out.append(f'<path d="{d}" fill="none" stroke="#888780" stroke-width="2" marker-end="url(#a)"/>')
    y2 = top(1) + bh // 2
    for i in (6, 9):
        yi = top(i) + bh // 2
        out.append(f'<path d="M{bx(CI) + bw} {yi} L{loop_x} {yi}" fill="none" stroke="#A32D2D" stroke-width="2" '
                   'stroke-dasharray="6 5"/>')
    out.append(f'<path d="M{loop_x} {top(9) + bh // 2} L{loop_x} {y2} L{bx(AI) + bw + 2} {y2}" fill="none" '
               'stroke="#A32D2D" stroke-width="2" stroke-dasharray="6 5" marker-end="url(#a)"/>'
               f'<text x="{bx(CI) + bw // 2}" y="{y2 - 10}" text-anchor="middle" class="loop">{LOOP_NOTE}</text>')
    for i, (who, lane, title, _, summary) in enumerate(STEPS):
        fill, stroke, tcol, scol = STYLE[who]
        x, y = bx(lane), top(i)
        out.append(f'<rect x="{x}" y="{y}" width="{bw}" height="{bh}" rx="10" fill="{fill}" stroke="{stroke}" stroke-width="1.6"/>'
                   f'<circle cx="{x + 26}" cy="{y + 22}" r="15" fill="{stroke}"/>'
                   f'<text x="{x + 26}" y="{y + 27}" text-anchor="middle" class="n">{i + 1}</text>'
                   f'<text x="{x + 50}" y="{y + 28}" class="t" fill="{tcol}">{title}</text>'
                   f'<text x="{x + 16}" y="{y + 51}" class="s" fill="{scol}">{summary}</text>')
    return w, h, "".join(out)


DETAILED_CSS = """*{box-sizing:border-box}
body{margin:0;background:#fff;font-family:"Segoe UI","Helvetica Neue",Arial,sans-serif;padding:30px 36px;color:#2C2C2A}
h1{font-size:28px;margin:0;text-align:center}p{text-align:center;color:#5F5E5A;margin:6px 0 20px;font-size:16px}
.grid{display:grid;grid-template-columns:repeat(5,1fr);gap:18px}.box{border:1.5px solid;border-radius:12px;padding:16px}
.head{display:flex;gap:12px;align-items:center;margin-bottom:12px}
.no{width:36px;height:36px;border-radius:50%;color:#fff;font-weight:700;line-height:36px;text-align:center;flex:none}
b{font-size:20px;display:block}small{font-size:14px}ul{margin:0;padding-left:18px}
li{font-size:15px;line-height:1.3;margin-bottom:8px}.group{list-style:none;margin:12px 0 8px -18px;font-weight:700}
.legend{text-align:center;margin-top:18px;font-size:15px;color:#444441}.legend span{margin:0 18px}
.key{display:inline-block;width:15px;height:15px;border:1.5px solid;border-radius:3px;margin-right:8px;vertical-align:-2px}"""


def detailed():
    """One box per step with everything it is responsible for: 1–5 in the top row, 6–10 in the bottom row."""
    w, h = 1800, 1440
    boxes = []
    for i, ((who, _, title, _, _), duties) in enumerate(zip(STEPS, DUTIES, strict=True)):
        fill, stroke, tcol, scol = STYLE[who]
        name, _, actor = title.partition(" · ")
        items = "".join(f'<li class="group">{html.escape(d[2:])}</li>' if d.startswith("# ")
                        else f"<li>{html.escape(d)}</li>" for d in duties)
        boxes.append(f'<div class="box" style="background:{fill};border-color:{stroke};color:{scol}"><div class="head">'
                     f'<div class="no" style="background:{stroke}">{i + 1}</div><div><b style="color:{tcol}">{name}</b>'
                     f'<small>{html.escape(ACTORS.get(actor, actor))}</small></div></div><ul>{items}</ul></div>')
    keys = [(AI, "AI agent (advises only)"), (PERSON, "Person decides"), (CI, "Automated, no AI")]
    legend_html = "".join(f'<span><i class="key" style="background:{STYLE[who][0]};border-color:{STYLE[who][1]}"></i>'
                          f'{text}</span>' for who, text in keys)
    return w, h, (f'<!doctype html><html lang="en"><head><meta charset="utf-8"><title>Testing flow</title><style>'
                  f'{DETAILED_CSS}</style></head><body><h1>{TITLE}</h1><p>Read 1 → 5 in the top row, then 6 → 10 in the '
                  f'bottom row</p><div class="grid">{"".join(boxes)}</div><div class="legend">{legend_html}'
                  f'<span>↻ {LOOP_NOTE}</span></div></body></html>')


def find_browser():
    names = ["chrome", "google-chrome", "chromium", "chromium-browser", "msedge", "microsoft-edge"]
    for name in names:
        if shutil.which(name):
            return shutil.which(name)
    for path in [r"C:\Program Files\Google\Chrome\Application\chrome.exe",
                 r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                 "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"]:
        if os.path.exists(path):
            return path
    sys.exit("No Chrome, Chromium or Edge found to render the PNG files.")


def render(browser, name, width, height, content, workdir):
    source = Path(workdir, name + ".html")
    source.write_text(content, encoding="utf-8")
    png = HERE / (name + ".png")
    subprocess.run([browser, "--headless=new", "--disable-gpu", "--hide-scrollbars", "--force-device-scale-factor=2",
                    f"--window-size={width},{height}", f"--screenshot={png}", source.resolve().as_uri()],
                   check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    print(f"wrote {png.relative_to(HERE.parent.parent)}")


def main():
    browser = find_browser()
    with tempfile.TemporaryDirectory() as workdir:
        w, h, svg = overview()
        render(browser, "testing-flow-overview", w, h, page(w, h, svg), workdir)
        w, h, svg = lanes()
        render(browser, "testing-flow-lanes", w, h, page(w, h, svg), workdir)
        render(browser, "testing-flow-detailed", *detailed(), workdir)


if __name__ == "__main__":
    main()
