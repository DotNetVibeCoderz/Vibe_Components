"""Captures the gallery with headless Chromium.

    dotnet run -c Release --project gallery/CivilEngineering.Gallery.Web     (in another terminal)
    python scripts/capture.py thumbnails      -> wwwroot/img/samples/<id>.webp, one picture per sample
    python scripts/capture.py screenshots     -> docs/screenshots/web-*.png, 1440 x 900

Needs: pip install playwright pillow; python -m playwright install chromium
Add sample ids or screenshot names after the mode to capture only those.
"""
import io
import pathlib
import sys

from PIL import Image
from playwright.sync_api import sync_playwright

URL = "http://localhost:5280"
WEB = pathlib.Path(__file__).resolve().parent.parent
DOCS = WEB.parent.parent / "docs" / "screenshots"

# The element that shows a sample best, where it is not the first visual.
VISUAL = {"portal-frame": ".viewer", "coordinate-transform": ".map svg", "offline-rag": ".result.markdown", "column-interaction": ".drawing"}
FIRST = ".blocks .viewer, .blocks .player canvas, .blocks .map svg, .blocks .drawing, .blocks .raster, .blocks .chart svg, .blocks .table-scroll"

# name: (path, viewport width, height, language, theme, element to scroll to, actions)
SCREENS = {
    "web-home": ("", 1440, 900, "en", "light", None, None),
    "web-home-directory": ("", 1440, 900, "en", "light", ".directory", None),
    "web-ifc-viewer": ("sample/ifc-viewer", 1440, 900, "en", "light", ".result.model3d", "pick"),
    "web-clash-detection": ("sample/clash-detection", 1440, 900, "en", "light", None, None),
    "web-portal-frame": ("sample/portal-frame", 1440, 900, "en", "light", None, None),
    "web-truss-bridge": ("sample/truss-bridge", 1440, 900, "en", "dark", None, None),
    "web-terrain": ("sample/terrain-relief", 1440, 900, "en", "light", None, None),
    "web-watershed-id": ("sample/watershed", 1440, 900, "id", "light", None, None),
    "web-flood": ("sample/flood-inundation", 1440, 900, "en", "light", None, "seek"),
    "web-traffic": ("sample/traffic-simulation", 1440, 900, "en", "light", None, "seek"),
    "web-bridge-twin-dark": ("sample/bridge-twin", 1440, 900, "en", "dark", None, None),
    "web-home-id-dark": ("", 1440, 900, "id", "dark", None, None),
    "web-code": ("sample/nakayasu-hydrograph?tab=code", 1440, 900, "en", "light", None, None),
    "web-mobile": ("sample/sni-1726-spectrum", 412, 900, "id", "light", None, None),
}


def ready(page):
    """Waits until the sample has run and every view has drawn."""
    page.wait_for_selector(".blocks", timeout=120_000)
    page.wait_for_function("""() => [...document.querySelectorAll('.viewer, .player')].every(v => v.dataset.ready)
        && [...document.querySelectorAll('.chart, .map')].every(c => c.querySelector('svg'))
        && [...document.querySelectorAll('.blocks img')].every(i => i.complete)""", timeout=60_000)
    page.wait_for_timeout(900)


def seek(page, share):
    page.evaluate("""share => document.querySelectorAll('.player').forEach(p => {
        const s = p.querySelector('input'); s.value = Math.round(s.max * share); s.dispatchEvent(new Event('input')); })""", share)
    page.wait_for_timeout(150)


def thumbnails(browser, wanted):
    page = browser.new_page(viewport={"width": 1180, "height": 900}, device_scale_factor=1.5)
    page.goto(URL)
    slugs = page.eval_on_selector_all(".domain li a", "a => a.map(x => x.getAttribute('href').split('/')[1])")
    page.close()
    out = WEB / "wwwroot" / "img" / "samples"
    out.mkdir(parents=True, exist_ok=True)
    for slug in slugs:
        if wanted and slug not in wanted:
            continue
        page = browser.new_page(viewport={"width": 960, "height": 900}, device_scale_factor=1.5, color_scheme="light")
        page.goto(f"{URL}/sample/{slug}")
        ready(page)
        seek(page, {"flood-inundation": 0.6, "shadow-study": 0.12}.get(slug, 0.45))
        page.add_style_tag(content=".viewer-hint, .viewer-tools { display: none !important } .viewer { height: 500px !important }")
        page.wait_for_timeout(500)
        shot = page.locator(VISUAL.get(slug, FIRST)).first.screenshot()
        image = Image.open(io.BytesIO(shot)).convert("RGB")
        w, h = image.size
        picture = page.locator(VISUAL.get(slug, FIRST)).first.evaluate("e => e.matches('.viewer, canvas, .raster') || !!e.querySelector('image')")
        if not picture or w / h > 2.6:  # charts and drawings are shown whole on a white card, pictures fill it
            cw = max(w, round(h * 16 / 9)) + 60
            card = Image.new("RGB", (cw, round(cw * 9 / 16)), image.getpixel((2, 2)) if picture else (255, 255, 255))
            card.paste(image, ((cw - w) // 2, (card.height - h) // 2))
            image = card
        else:
            target = min(h, round(w * 9 / 16))
            top = (h - target) // 2
            width = min(w, round(target * 16 / 9))
            image = image.crop(((w - width) // 2, top, (w + width) // 2, top + target))
        image.resize((640, 360), Image.LANCZOS).save(out / f"{slug}.webp", quality=82, method=6)
        print(slug)
        page.close()


def screenshots(browser, wanted):
    DOCS.mkdir(parents=True, exist_ok=True)
    for name, (path, width, height, lang, theme, target, action) in SCREENS.items():
        if wanted and name not in wanted:
            continue
        context = browser.new_context(viewport={"width": width, "height": height}, color_scheme=theme)
        context.add_cookies([{"name": "lang", "value": lang, "url": URL}, {"name": "theme", "value": theme, "url": URL}])
        page = context.new_page()
        errors = []
        page.on("pageerror", lambda e: errors.append(str(e)))
        page.on("console", lambda m: errors.append(m.text) if m.type == "error" else None)
        page.goto(f"{URL}/{path}")
        page.wait_for_load_state("networkidle")
        if path.startswith("sample") and "tab=" not in path:
            ready(page)
        else:
            page.wait_for_timeout(2400)
        if action == "seek":
            seek(page, 0.55)
        if target:
            page.evaluate("t => { const e = document.querySelector(t); window.scrollTo({ top: e.getBoundingClientRect().top + scrollY - 70, behavior: 'instant' }); }", target)
            page.wait_for_timeout(500)
        if action == "pick":
            box = page.locator(".viewer canvas").bounding_box()
            page.mouse.click(box["x"] + box["width"] * 0.42, box["y"] + box["height"] * 0.52)
            page.wait_for_timeout(500)
        page.screenshot(path=str(DOCS / f"{name}.png"))
        print(name, errors or "")
        context.close()


if __name__ == "__main__":
    mode, wanted = (sys.argv[1] if len(sys.argv) > 1 else "screenshots"), sys.argv[2:]
    with sync_playwright() as p:
        chromium = p.chromium.launch(args=["--use-gl=angle", "--use-angle=swiftshader", "--enable-unsafe-swiftshader", "--ignore-gpu-blocklist"])
        (thumbnails if mode == "thumbnails" else screenshots)(chromium, wanted)
        chromium.close()
