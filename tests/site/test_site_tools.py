from __future__ import annotations

import importlib.util
import shutil
import tempfile
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]


def _load_module(name: str, rel_path: str):
    spec = importlib.util.spec_from_file_location(name, REPO_ROOT / rel_path)
    assert spec and spec.loader
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


check_mod = _load_module("check_site_seo", "tools/site/check_site_seo.py")
sync_mod = _load_module("sync_release", "tools/site/sync_release.py")


class SiteToolsTests(unittest.TestCase):
    def _copy_site(self, tmpdir: str) -> Path:
        root = Path(tmpdir)
        shutil.copytree(REPO_ROOT / "site", root / "site")
        return root

    def test_live_site_passes_seo_check(self) -> None:
        result = check_mod.check_site(REPO_ROOT)
        self.assertTrue(result["ok"], f"Unexpected SEO findings: {result['findings']}")
        self.assertEqual(result["htmlCount"], 51)
        self.assertEqual(result["indexableCount"], 50)
        self.assertEqual(result["releaseVersion"], "v0.8.1-playtest")

    def test_live_site_passes_sync_check(self) -> None:
        changed = sync_mod.sync_site(
            root=REPO_ROOT,
            version="0.8.1-playtest",
            size="69.32 MB",
            sha256="ac3ea6b22e38500260fb83a41f71c7af39d95f59bfb8558729cfcc082bbbf408",
            check=True,
        )
        self.assertEqual(changed, [], f"Expected live site to be in sync, drifted: {changed}")

    def test_seo_check_catches_injected_regressions(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = self._copy_site(tmp)

            # 1. Invalid JSON-LD + trademark + em-dash + broken link in faq.html
            faq = root / "site" / "faq.html"
            faq_text = faq.read_text(encoding="utf-8")
            faq_text = faq_text.replace('"@type": "FAQPage"', '"@type": FAQPage')  # invalid JSON
            faq_text = faq_text.replace("Daylight Light Mode", "WinCC Light")
            faq_text = faq_text.replace("Quick Answers", "Quick Answers \u2014 Broken")
            faq_text = faq_text.replace('href="glossary.html"', 'href="does-not-exist.html"', 1)
            faq.write_text(faq_text, encoding="utf-8")

            # 2. Meta description too short in about.html
            about = root / "site" / "about.html"
            about_text = about.read_text(encoding="utf-8")
            import re
            about_text = re.sub(
                r'<meta name="description" content="[^"]*">',
                '<meta name="description" content="Too short.">',
                about_text,
            )
            about.write_text(about_text, encoding="utf-8")

            # 3. Sitemap mismatch
            sm = root / "site" / "sitemap.xml"
            sm.write_text(sm.read_text(encoding="utf-8").replace("https://windparksim.com/faq.html", "https://windparksim.com/removed.html"), encoding="utf-8")

            # 4. Version mismatch in app.js
            app = root / "site" / "assets" / "app.js"
            app.write_text(app.read_text(encoding="utf-8").replace("v0.8.1-playtest", "v9.9.9-test", 1), encoding="utf-8")

            result = check_mod.check_site(root)
            self.assertFalse(result["ok"])
            rules = {f["rule"] for f in result["findings"]}
            for expected_rule in (
                "jsonld_invalid",
                "trademark",
                "em_dash",
                "broken_link",
                "meta_desc_length",
                "sitemap_missing_url",
                "sitemap_extra_url",
                "version_mismatch",
            ):
                self.assertIn(expected_rule, rules, f"Missing expected rule '{expected_rule}' in {rules}")

    def test_sync_release_updates_copy_and_preserves_changelog_history(self) -> None:
        new_ver = "0.9.0-playtest"
        new_size = "71.45 MB"
        new_sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
        new_date = "2027-01-15"

        with tempfile.TemporaryDirectory() as tmp:
            root = self._copy_site(tmp)
            cl_path = root / "site" / "changelog.html"
            cl_before = cl_path.read_text(encoding="utf-8")
            main_before = sync_mod.MAIN_BLOCK_RE.search(cl_before).group(1)

            # Dry run must not modify anything
            dry_changed = sync_mod.sync_site(
                root=root,
                version=new_ver,
                size=new_size,
                sha256=new_sha,
                lastmod=new_date,
                touch_changelog=True,
                dry_run=True,
            )
            self.assertEqual(len(dry_changed), 53)  # 51 HTML + app.js + sitemap.xml
            self.assertIn("v0.8.1-playtest", (root / "site" / "assets" / "app.js").read_text(encoding="utf-8"))

            # Real sync
            changed = sync_mod.sync_site(
                root=root,
                version=new_ver,
                size=new_size,
                sha256=new_sha,
                lastmod=new_date,
                touch_changelog=True,
            )
            self.assertEqual(len(changed), 53)

            # changelog.html <main> history must be untouched byte-for-byte
            cl_after = cl_path.read_text(encoding="utf-8")
            main_after = sync_mod.MAIN_BLOCK_RE.search(cl_after).group(1)
            self.assertEqual(main_after, main_before)
            self.assertIn('id="v0-8-1-playtest"', main_after)
            self.assertIn('id="v0-8-0-playtest"', main_after)
            self.assertIn(f"releases/download/v{new_ver}/WindPark-v{new_ver}-win-x64.zip", cl_after[: cl_after.index("<main")])

            # download.html updated fields
            dl_after = (root / "site" / "download.html").read_text(encoding="utf-8")
            self.assertIn(f"<span>Archive Size</span><strong>{new_size}</strong>", dl_after)
            self.assertIn(f"# Expected SHA-256: {new_sha}", dl_after)
            self.assertIn(f"Latest Release: <code>v{new_ver}</code>", dl_after)

            # sitemap.xml updated lastmod for root, download, changelog
            sm_after = (root / "site" / "sitemap.xml").read_text(encoding="utf-8")
            self.assertIn(f"<loc>https://windparksim.com/</loc>\n    <lastmod>{new_date}</lastmod>", sm_after.replace("\r\n", "\n"))
            self.assertIn(f"<loc>https://windparksim.com/download.html</loc><lastmod>{new_date}</lastmod>", sm_after)
            self.assertIn(f"<loc>https://windparksim.com/changelog.html</loc><lastmod>{new_date}</lastmod>", sm_after)

            # Follow-up check + full SEO check pass
            self.assertEqual(
                sync_mod.sync_site(root=root, version=new_ver, size=new_size, sha256=new_sha, check=True),
                [],
            )
            seo_res = check_mod.check_site(root)
            self.assertTrue(seo_res["ok"], f"SEO check failed after sync: {seo_res['findings']}")
            self.assertEqual(seo_res["releaseVersion"], f"v{new_ver}")


if __name__ == "__main__":
    unittest.main()
