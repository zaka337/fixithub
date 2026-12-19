"""Builds README.pdf from README.md (+ requirement map, test report summary, demo evidence) with python-markdown and headless Edge/Chrome."""
import re, subprocess, pathlib, sys
import markdown

root = pathlib.Path(__file__).resolve().parent.parent
svg = """<svg viewBox='0 0 900 330' xmlns='http://www.w3.org/2000/svg' font-family='Segoe UI, Arial' font-size='13'>
<defs><marker id='a' markerWidth='8' markerHeight='8' refX='7' refY='4' orient='auto'><path d='M0,0 L8,4 L0,8 z' fill='#34495e'/></marker></defs>
<rect x='5' y='5' width='410' height='320' rx='10' fill='#eef4fb' stroke='#0f4c81'/><text x='20' y='28' font-weight='700' fill='#0f4c81'>MAUI Blazor Hybrid client</text>
<rect x='25' y='45' width='120' height='34' rx='6' fill='#fff' stroke='#0f4c81'/><text x='85' y='67' text-anchor='middle'>Pages / FixItHub.UI</text>
<rect x='170' y='45' width='225' height='34' rx='6' fill='#fff' stroke='#0f4c81'/><text x='282' y='67' text-anchor='middle'>LoggingRequestReader (Decorator)</text>
<rect x='170' y='100' width='225' height='34' rx='6' fill='#fff' stroke='#0f4c81'/><text x='282' y='122' text-anchor='middle'>StrategyRequestReader + Selector</text>
<rect x='170' y='160' width='105' height='34' rx='6' fill='#fff' stroke='#0f4c81'/><text x='222' y='182' text-anchor='middle'>Remote strategy</text>
<rect x='290' y='160' width='105' height='34' rx='6' fill='#fff' stroke='#0f4c81'/><text x='342' y='182' text-anchor='middle'>Local strategy</text>
<rect x='290' y='225' width='105' height='42' rx='6' fill='#fdf6e3' stroke='#b58900'/><text x='342' y='243' text-anchor='middle'>SQLite</text><text x='342' y='259' text-anchor='middle' font-size='11'>copy + ReadCache + queue</text>
<rect x='25' y='160' width='120' height='34' rx='6' fill='#fff' stroke='#0f4c81'/><text x='85' y='182' text-anchor='middle'>AssistantChat</text>
<path d='M145,62 L170,62 M282,79 L282,100 M222,134 L222,160 M342,134 L342,160 M342,194 L342,225' stroke='#34495e' fill='none' marker-end='url(#a)'/>
<rect x='485' y='5' width='410' height='320' rx='10' fill='#eef8f1' stroke='#116329'/><text x='500' y='28' font-weight='700' fill='#116329'>ASP.NET Core API (container / Azure)</text>
<rect x='505' y='45' width='370' height='34' rx='6' fill='#fff' stroke='#116329'/><text x='690' y='67' text-anchor='middle'>Endpoints: JWT, role policies, /health/ready</text>
<rect x='505' y='100' width='370' height='34' rx='6' fill='#fff' stroke='#116329'/><text x='690' y='122' text-anchor='middle'>Application services (ownership + role checks)</text>
<rect x='505' y='160' width='115' height='42' rx='6' fill='#fff' stroke='#116329'/><text x='562' y='178' text-anchor='middle'>IMemoryCache</text><text x='562' y='194' text-anchor='middle' font-size='11'>catalogue</text>
<rect x='632' y='160' width='115' height='42' rx='6' fill='#fff' stroke='#116329'/><text x='690' y='178' text-anchor='middle'>Redis</text><text x='690' y='194' text-anchor='middle' font-size='11'>Coordinator summary</text>
<rect x='760' y='160' width='115' height='42' rx='6' fill='#fff' stroke='#116329'/><text x='817' y='178' text-anchor='middle'>PostgreSQL</text><text x='817' y='194' text-anchor='middle' font-size='11'>named volume</text>
<rect x='505' y='225' width='230' height='42' rx='6' fill='#fff' stroke='#116329'/><text x='620' y='243' text-anchor='middle'>GroundingRetriever + AssistantService</text><text x='620' y='259' text-anchor='middle' font-size='11'>authorized RAG, citations</text>
<rect x='750' y='225' width='125' height='42' rx='6' fill='#fff' stroke='#116329'/><text x='812' y='243' text-anchor='middle'>AI provider</text><text x='812' y='259' text-anchor='middle' font-size='11'>OpenAI / Offline</text>
<path d='M690,79 L690,100 M690,134 L562,160 M690,134 L690,160 M690,134 L817,160 M620,134 L620,225 M735,246 L750,246' stroke='#34495e' fill='none' marker-end='url(#a)'/>
<path d='M395,177 C440,177 440,62 505,62' stroke='#34495e' fill='none' marker-end='url(#a)'/><text x='418' y='120' font-size='11' fill='#34495e'>HTTPS+JWT</text>
<path d='M145,177 C160,300 470,300 505,246' stroke='#34495e' fill='none' marker-end='url(#a)'/><text x='250' y='300' font-size='11' fill='#34495e'>HTTPS+JWT (no AI key on the client)</text>
</svg>"""

md = (root / "README.md").read_text(encoding="utf-8")
md = re.sub(r"```mermaid.*?```", "@@SVG@@", md, flags=re.S)
body = markdown.markdown(md, extensions=["tables", "fenced_code"])
body = body.replace("<p>@@SVG@@</p>", f"<figure>{svg}<figcaption>Figure 1. Architecture and data flow</figcaption></figure>")

extra = ""
for title, f in [("Appendix A. Requirement to test mapping", "docs/REQUIREMENT_TEST_MAP.md"), ("Appendix B. Demonstration evidence (expected vs observed)", "docs/DEMO_EVIDENCE.md"),
                 ("Appendix C. Azure deployment", "docs/AZURE_DEPLOYMENT.md"), ("Appendix D. Release builds", "docs/RELEASE_BUILDS.md")]:
    p = root / f
    if p.exists():
        extra += f"<div class='pagebreak'></div><h2>{title}</h2>" + markdown.markdown(re.sub(r"^# .*\n", "", p.read_text(encoding='utf-8')), extensions=["tables", "fenced_code"])

css = """@page{size:A4;margin:16mm 14mm}body{font:10.5pt/1.45 'Segoe UI',Arial,sans-serif;color:#1d2733}h1{font-size:24pt;color:#0f4c81}h2{font-size:15pt;color:#0f4c81;border-bottom:2px solid #d6dfe9;padding-bottom:3px;margin-top:22px;page-break-after:avoid}h3{font-size:12pt;color:#1b4f8a;page-break-after:avoid}
table{border-collapse:collapse;width:100%;margin:8px 0 12px;font-size:9pt}th{background:#e4edf7;text-align:left}th,td{border:1px solid #c9d4e0;padding:3px 6px;vertical-align:top;word-break:break-word}tr{page-break-inside:avoid}
code,pre{font-family:Consolas,'Courier New',monospace;font-size:8.8pt}pre{background:#f3f5f8;border:1px solid #d6dfe9;border-radius:6px;padding:7px 9px;white-space:pre-wrap;page-break-inside:avoid}
figure{margin:10px 0;text-align:center;page-break-inside:avoid}figure svg{width:100%}figcaption{font-size:9pt;color:#4a5568;font-style:italic}.pagebreak{page-break-before:always}"""
html = f"<!doctype html><meta charset='utf-8'><title>FixItHub README</title><style>{css}</style><body>{body}{extra}</body>"
out_html = root / "docs" / "README_extended.html"
out_html.write_text(html, encoding="utf-8")

browser = next(p for p in [r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", r"C:\Program Files\Google\Chrome\Application\chrome.exe"] if pathlib.Path(p).exists())
pdf = root / "README.pdf"
subprocess.run([browser, "--headless=new", "--disable-gpu", "--no-pdf-header-footer", f"--print-to-pdf={pdf}", out_html.as_uri()], check=True, timeout=180)
print("wrote", pdf, pdf.stat().st_size)
