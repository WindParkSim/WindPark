/* WindPark Unified Docs Navigation (WindPark Guide & Core Concepts)
 *
 * SINGLE SOURCE OF TRUTH: HOW TO ADD, INSERT, SPLIT, OR REORDER PAGES:
 * 1. Create or split your HTML page under site/guide/<slug>.html or
 *    site/concepts/<slug>.html using the matching docs layout shell with:
 *    <body data-docs-book="guide|concepts" data-docs-slug="<slug>" data-docs-root="../">
 * 2. Add, insert, split, or reorder the single entry in BOOKS below.
 *    The left sidebar, mobile chapter picker, and Back/Forward bottom pager
 *    update automatically across every page in that book.
 * 3. Add the URL to site/sitemap.xml and its summary card to the book overview
 *    page (site/guide/index.html or site/learn.html).
 */

(function () {
  "use strict";

  const BOOKS = {
    guide: {
      label: "WindPark Guide",
      unitLabel: "Ch.",
      groups: [
        {
          part: "Part I: Orientation & Architecture",
          items: [
            { slug: "index", path: "guide/index.html", title: "Welcome & Introduction" },
            { slug: "main-screen", path: "guide/main-screen.html", title: "Main Screen Overview" },
            { slug: "ot-hierarchy", path: "guide/ot-hierarchy.html", title: "The OT 4-Tier Hierarchy" },
            { slug: "overview-mimic-forecast", path: "guide/overview-mimic-forecast.html", title: "Overview, Mimic & Forecast" }
          ]
        },
        {
          part: "Part II: Monitoring & Alerts",
          items: [
            { slug: "alarms", path: "guide/alarms.html", title: "Managing Alarms & Pop-outs" },
            { slug: "reports", path: "guide/reports.html", title: "Reports, Sensors & Logs" },
            { slug: "alerts", path: "guide/alerts.html", title: "Watchlists & User Alarms" }
          ]
        },
        {
          part: "Part III: Core Plant Operations",
          items: [
            { slug: "turbines", path: "guide/turbines.html", title: "Turbine Management" },
            { slug: "dispatch-work-orders", path: "guide/dispatch-work-orders.html", title: "Dispatching & Work Orders" },
            { slug: "workforce-hiring", path: "guide/workforce-hiring.html", title: "Workforce Management & Hiring" },
            { slug: "compliance-inspections", path: "guide/compliance-inspections.html", title: "Compliance & Inspections" },
            { slug: "demand-finance", path: "guide/demand-finance.html", title: "Demand, LMP & Finance" },
            { slug: "bess", path: "guide/bess.html", title: "Leveraging the BESS" },
            { slug: "switchyard", path: "guide/switchyard.html", title: "The Switchyard" },
            { slug: "construction", path: "guide/construction.html", title: "Construction" }
          ]
        },
        {
          part: "Part IV: Emergency Response",
          items: [
            { slug: "emergencies", path: "guide/emergencies.html", title: "Police, Fire, EMS & SAR" },
            { slug: "catastrophic-response", path: "guide/catastrophic-response.html", title: "Catastrophic Response & ESD" }
          ]
        }
      ]
    },
    concepts: {
      label: "Core Concepts",
      unitLabel: "Pg.",
      groups: [
        {
          part: "Start Here",
          items: [
            { slug: "overview", path: "learn.html", title: "Core Concepts Overview" }
          ]
        },
        {
          part: "The Basics",
          isBasics: true,
          items: [
            { slug: "basics-power-of-wind", path: "concepts/basics-power-of-wind.html", title: "The Power of the Wind", badge: "B1" },
            { slug: "basics-generators", path: "concepts/basics-generators.html", title: "How Generators Make Electricity", badge: "B2" },
            { slug: "basics-gears", path: "concepts/basics-gears.html", title: "Gears & a Gentle Breeze", badge: "B3" },
            { slug: "basics-electricity-journey", path: "concepts/basics-electricity-journey.html", title: "Electricity: There to Here", badge: "B4" },
            { slug: "basics-operators", path: "concepts/basics-operators.html", title: "Power Plant Operators", badge: "B5" },
            { slug: "basics-storms-lightning", path: "concepts/basics-storms-lightning.html", title: "Storms & Lightning Safety", badge: "B6" },
            { slug: "basics-giant-batteries", path: "concepts/basics-giant-batteries.html", title: "Utility Battery Storage (BESS)", badge: "B7" },
            { slug: "basics-safety-locks", path: "concepts/basics-safety-locks.html", title: "Safety Locks (LOTO)", badge: "B8" }
          ]
        },
        {
          part: "Part 1: Turbines & Aerodynamics",
          items: [
            { slug: "turbine-anatomy", path: "concepts/turbine-anatomy.html", title: "Turbine Anatomy & Motions", badge: "01" },
            { slug: "wakes-and-siting", path: "concepts/wakes-and-siting.html", title: "Wind Resource, Terrain & Wakes", badge: "02" },
            { slug: "power-curves-physics", path: "concepts/power-curves-physics.html", title: "Power Curves & Aerodynamics", badge: "03" },
            { slug: "drivetrain-and-converters", path: "concepts/drivetrain-and-converters.html", title: "Drivetrains & Converters", badge: "04" }
          ]
        },
        {
          part: "Part 2: Grid, Markets & Storage",
          items: [
            { slug: "electrical-balance-of-plant", path: "concepts/electrical-balance-of-plant.html", title: "Collection & Voltage Ladder", badge: "05" },
            { slug: "grid-markets-curtailment", path: "concepts/grid-markets-curtailment.html", title: "Grid Markets & Negative Prices", badge: "06" },
            { slug: "bess-and-black-start", path: "concepts/bess-and-black-start.html", title: "BESS & Black-Start", badge: "07" }
          ]
        },
        {
          part: "Part 3: Control, Safety & Lifecycle",
          items: [
            { slug: "scada-ot-layers", path: "concepts/scada-ot-layers.html", title: "SCADA, PPC & OT Layers", badge: "08" },
            { slug: "alarm-triage-monitoring", path: "concepts/alarm-triage-monitoring.html", title: "Alarm Triage & Ergonomics", badge: "09" },
            { slug: "safety-loto-maintenance", path: "concepts/safety-loto-maintenance.html", title: "Safety, LOTO & Maintenance", badge: "10" },
            { slug: "weather-wildlife-stewardship", path: "concepts/weather-wildlife-stewardship.html", title: "Weather, Wildlife & Community", badge: "11" },
            { slug: "environmental-myths-facts", path: "concepts/environmental-myths-facts.html", title: "Environmental Protection & Myths", badge: "12" },
            { slug: "lifecycle-security-esd", path: "concepts/lifecycle-security-esd.html", title: "Lifecycle, Recycling & Offshore", badge: "13" }
          ]
        }
      ]
    }
  };

  const bookKey = document.body.getAttribute("data-docs-book");
  const book = bookKey ? BOOKS[bookKey] : null;
  if (!book) {
    return;
  }

  const activeSlug = document.body.getAttribute("data-docs-slug") || "";
  const rootPrefix = document.body.getAttribute("data-docs-root") || "";
  const scrollKey = "wp_docs_sidebar_scroll_" + bookKey;

  function resolveHref(siteRelPath) {
    return rootPrefix + siteRelPath;
  }

  function esc(value) {
    return String(value)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  const flatItems = [];
  let seq = 0;
  book.groups.forEach(function (group) {
    group.items.forEach(function (item) {
      seq += 1;
      flatItems.push({
        num: seq,
        slug: item.slug,
        href: resolveHref(item.path),
        title: item.title,
        badge: item.badge || String(seq).padStart(2, "0"),
        isBasics: !!group.isBasics,
        part: group.part
      });
    });
  });

  function buildTocMarkup() {
    let idx = 0;
    return book.groups.map(function (group) {
      const grpCls = group.isBasics ? "docs-toc-group docs-toc-group--basics" : "docs-toc-group";
      const links = group.items.map(function (item) {
        idx += 1;
        const badge = item.badge || (bookKey === "guide" ? String(idx).padStart(2, "0") : "--");
        const current = item.slug === activeSlug ? ' aria-current="page"' : "";
        return '<li><a class="guide-toc-link" href="' + esc(resolveHref(item.path)) + '"' + current + '>' +
          '<span class="guide-toc-num">' + esc(badge) + '</span>' +
          '<span>' + esc(item.title) + '</span></a></li>';
      }).join("");
      return '<div class="' + grpCls + '">' +
        '<div class="docs-toc-part">' + esc(group.part) + '</div>' +
        '<ul class="guide-toc-list">' + links + '</ul>' +
        '</div>';
    }).join("");
  }

  const tocMarkup = buildTocMarkup();
  const activeIndex = flatItems.findIndex(function (i) { return i.slug === activeSlug; });
  const activeItem = activeIndex >= 0 ? flatItems[activeIndex] : flatItems[0];

  // 1. Desktop Sticky Left Sidebar + Synchronous Zero-Jump Scroll Restoration
  const sidebar = document.querySelector("[data-docs-sidebar]");
  if (sidebar) {
    sidebar.innerHTML =
      '<div class="docs-sidebar-head"><span>' + esc(book.label) + '</span><span>' + flatItems.length + ' ' + esc(book.unitLabel) + '</span></div>' +
      tocMarkup;

    try {
      const saved = sessionStorage.getItem(scrollKey);
      if (saved !== null) {
        sidebar.scrollTop = parseInt(saved, 10) || 0;
      }
    } catch (_err) {
      // sessionStorage may be unavailable in restricted contexts
    }

    // Persist scroll position on scroll and immediately before leaving page
    sidebar.addEventListener("scroll", function () {
      try {
        sessionStorage.setItem(scrollKey, String(sidebar.scrollTop));
      } catch (_err) {
        // ignore
      }
    }, { passive: true });

    sidebar.querySelectorAll("a").forEach(function (link) {
      link.addEventListener("click", function () {
        try {
          sessionStorage.setItem(scrollKey, String(sidebar.scrollTop));
        } catch (_err) {
          // ignore
        }
      });
    });

    // Only nudge active link into view if it is completely outside the sidebar viewport
    const curLink = sidebar.querySelector('[aria-current="page"]');
    if (curLink) {
      const sRect = sidebar.getBoundingClientRect();
      const lRect = curLink.getBoundingClientRect();
      if (lRect.top < sRect.top + 8 || lRect.bottom > sRect.bottom - 8) {
        curLink.scrollIntoView({ block: "nearest" });
      }
    }
  }

  // 2. Mobile Collapsible Chapter Picker
  const mobileToc = document.querySelector("[data-docs-mobile-toc]");
  if (mobileToc && activeItem) {
    mobileToc.innerHTML =
      '<details>' +
      '<summary><span>' + esc(book.label) + ': ' + esc(activeItem.title) + '</span><span aria-hidden="true">&#9662;</span></summary>' +
      '<div class="docs-mobile-toc-body">' + tocMarkup + '</div>' +
      '</details>';
  }

  // 3. Right Margin "On This Page" TOC + Scroll-Spy Highlight
  const rightToc = document.querySelector("[data-docs-toc-right]");
  const headings = Array.from(document.querySelectorAll(".guide-article h2[id]"));
  let rightHtml = "";
  if (rightToc && headings.length > 0) {
    const items = headings.map(function (h) {
      return '<li><a href="#' + esc(h.id) + '" data-spy-id="' + esc(h.id) + '">' + esc(h.textContent.trim()) + '</a></li>';
    }).join("");
    rightHtml += '<div class="docs-toc-right-title">On This Page</div><ul class="docs-toc-right-list">' + items + '</ul>';
  }

  // 3b. Dock Related Core Concept links quietly into the right rail on desktop
  const conceptBoxes = Array.from(document.querySelectorAll(".guide-article .guide-concept-box"));
  if (rightToc && conceptBoxes.length > 0) {
    const seenHrefs = new Set();
    const conceptItems = [];
    conceptBoxes.forEach(function (box) {
      box.querySelectorAll(".guide-concept-link").forEach(function (a) {
        const href = a.getAttribute("href") || "";
        if (!href || seenHrefs.has(href)) {
          return;
        }
        seenHrefs.add(href);
        const label = a.textContent.replace(/\s*\u2192\s*$/, "").trim();
        conceptItems.push('<li><a href="' + esc(href) + '">' + esc(label) + ' &rarr;</a></li>');
      });
    });
    if (conceptItems.length > 0) {
      rightHtml += '<div class="docs-rail-concepts"><div class="docs-rail-concepts-title">Related Concepts</div>' +
        '<ul class="docs-rail-concepts-list">' + conceptItems.join("") + '</ul></div>';
      document.body.classList.add("has-rail-concepts");
    }
  }

  if (rightToc && rightHtml) {
    rightToc.hidden = false;
    rightToc.innerHTML = rightHtml;

    const spyLinks = Array.from(rightToc.querySelectorAll("[data-spy-id]"));
    if (spyLinks.length > 0) {
      spyLinks[0].classList.add("is-active");
    }
    if (headings.length > 0 && "IntersectionObserver" in window) {
      const obs = new IntersectionObserver(function (entries) {
        entries.forEach(function (entry) {
          if (entry.isIntersecting) {
            spyLinks.forEach(function (a) {
              a.classList.toggle("is-active", a.getAttribute("data-spy-id") === entry.target.id);
            });
          }
        });
      }, { rootMargin: "-76px 0px -65% 0px", threshold: 0 });
      headings.forEach(function (h) { obs.observe(h); });
    }
  } else if (rightToc) {
    rightToc.hidden = true;
  }

  // 4. Bottom Back / Forward (Previous / Next) Pager
  const pager = document.querySelector("[data-docs-pager]");
  if (pager && activeIndex >= 0) {
    const prev = activeIndex > 0 ? flatItems[activeIndex - 1] : null;
    const next = activeIndex < flatItems.length - 1 ? flatItems[activeIndex + 1] : null;
    const prevHtml = prev
      ? '<a class="pager-link" href="' + esc(prev.href) + '">' +
        '<span class="pager-dir">&larr; Back: ' + esc(prev.part) + '</span>' +
        '<span class="pager-title">' + esc(prev.title) + '</span></a>'
      : '<div class="guide-pager-spacer"></div>';
    const nextHtml = next
      ? '<a class="pager-link pager-link--next" href="' + esc(next.href) + '">' +
        '<span class="pager-dir">Next: ' + esc(next.part) + ' &rarr;</span>' +
        '<span class="pager-title">' + esc(next.title) + '</span></a>'
      : '<div class="guide-pager-spacer"></div>';
    pager.innerHTML = prevHtml + nextHtml;
  }
})();
