/* WindPark Guide Navigation: Single Source of Truth
 *
 * HOW TO EXTEND, INSERT, SPLIT, OR REORDER CHAPTERS (3-STEP RECIPE):
 * 1. Create or split site/guide/<new-slug>.html using an existing chapter as
 *    a template, and set <body data-guide-slug="<new-slug>">.
 * 2. Add, split, or reorder the single entry in GUIDE_PARTS below.
 *    The left sidebar TOC, mobile chapter picker, and Prev/Next pager on ALL
 *    guide pages update automatically from this array.
 * 3. Add the new URL to site/sitemap.xml and its summary card to the directory
 *    grid inside site/guide/index.html.
 */

(function () {
  "use strict";

  const GUIDE_PARTS = [
    {
      part: "Part I: Orientation & Architecture",
      items: [
        { slug: "index", href: "index.html", title: "Welcome & Introduction" },
        { slug: "main-screen", href: "main-screen.html", title: "Main Screen Overview" },
        { slug: "ot-hierarchy", href: "ot-hierarchy.html", title: "The OT 4-Tier Hierarchy" },
        { slug: "overview-mimic-forecast", href: "overview-mimic-forecast.html", title: "Overview, Mimic & Forecast" }
      ]
    },
    {
      part: "Part II: Monitoring & Alerts",
      items: [
        { slug: "alarms", href: "alarms.html", title: "Managing Alarms & Pop-outs" },
        { slug: "reports", href: "reports.html", title: "Reports, Sensors & Logs" },
        { slug: "alerts", href: "alerts.html", title: "Watchlists & User Alarms" }
      ]
    },
    {
      part: "Part III: Core Plant Operations",
      items: [
        { slug: "turbines", href: "turbines.html", title: "Turbine Management" },
        { slug: "dispatch-work-orders", href: "dispatch-work-orders.html", title: "Dispatching & Work Orders" },
        { slug: "demand-finance", href: "demand-finance.html", title: "Demand, LMP & Finance" },
        { slug: "bess", href: "bess.html", title: "Leveraging the BESS" },
        { slug: "switchyard", href: "switchyard.html", title: "The Switchyard" },
        { slug: "construction", href: "construction.html", title: "Construction" }
      ]
    },
    {
      part: "Part IV: Emergency Response",
      items: [
        { slug: "emergencies", href: "emergencies.html", title: "Police, Fire, EMS & SAR" },
        { slug: "catastrophic-response", href: "catastrophic-response.html", title: "Catastrophic Response & ESD" }
      ]
    }
  ];

  const activeSlug = document.body.getAttribute("data-guide-slug") || "index";
  const flatItems = [];
  let chapterCounter = 0;

  GUIDE_PARTS.forEach(function (group) {
    group.items.forEach(function (item) {
      chapterCounter += 1;
      flatItems.push({
        num: chapterCounter,
        slug: item.slug,
        href: item.href,
        title: item.title,
        part: group.part
      });
    });
  });

  function escapeHtml(value) {
    return String(value)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  function buildTocHtml() {
    let idx = 0;
    return GUIDE_PARTS.map(function (group) {
      const links = group.items.map(function (item) {
        idx += 1;
        const current = item.slug === activeSlug ? ' aria-current="page"' : "";
        return '<li><a class="guide-toc-link" href="' + escapeHtml(item.href) + '"' + current + '>' +
          '<span class="guide-toc-num">' + String(idx).padStart(2, "0") + '</span>' +
          '<span>' + escapeHtml(item.title) + '</span></a></li>';
      }).join("");
      return '<div class="guide-toc-group">' +
        '<div class="guide-toc-part">' + escapeHtml(group.part) + '</div>' +
        '<ul class="guide-toc-list">' + links + '</ul>' +
        '</div>';
    }).join("");
  }

  const tocMarkup = buildTocHtml();
  const activeIndex = flatItems.findIndex(function (i) { return i.slug === activeSlug; });
  const activeItem = activeIndex >= 0 ? flatItems[activeIndex] : flatItems[0];

  // 1. Desktop Sticky Sidebar TOC
  const sidebar = document.querySelector("[data-guide-sidebar]");
  if (sidebar) {
    sidebar.innerHTML =
      '<div class="guide-sidebar-title"><span>WindPark Guide</span><span>' + flatItems.length + ' Ch.</span></div>' +
      tocMarkup;
  }

  // 2. Mobile Collapsible Chapter Picker
  const mobileToc = document.querySelector("[data-guide-mobile-toc]");
  if (mobileToc && activeItem) {
    mobileToc.innerHTML =
      '<details>' +
      '<summary><span>Ch. ' + activeItem.num + ' of ' + flatItems.length + ': ' + escapeHtml(activeItem.title) + '</span><span aria-hidden="true">&#9662;</span></summary>' +
      '<div class="guide-mobile-toc-body">' + tocMarkup + '</div>' +
      '</details>';
  }

  // 3. Auto-Generated "On This Page" Section Links
  const onPage = document.querySelector("[data-guide-onpage]");
  const headings = Array.from(document.querySelectorAll(".guide-article h2[id]"));
  if (onPage && headings.length > 0) {
    const links = headings.map(function (h) {
      return '<a href="#' + escapeHtml(h.id) + '">' + escapeHtml(h.textContent.trim()) + '</a>';
    }).join("");
    onPage.innerHTML = '<span class="guide-onpage-label">On this page:</span>' + links;
  } else if (onPage) {
    onPage.hidden = true;
  }

  // 4. Auto-Computed Previous / Next Chapter Pager
  const pager = document.querySelector("[data-guide-pager]");
  if (pager && activeIndex >= 0) {
    const prev = activeIndex > 0 ? flatItems[activeIndex - 1] : null;
    const next = activeIndex < flatItems.length - 1 ? flatItems[activeIndex + 1] : null;
    const prevHtml = prev
      ? '<a class="pager-link" href="' + escapeHtml(prev.href) + '">' +
        '<span class="pager-dir">&larr; Previous (Ch. ' + prev.num + ')</span>' +
        '<span class="pager-title">' + escapeHtml(prev.title) + '</span></a>'
      : '<div class="guide-pager-spacer"></div>';
    const nextHtml = next
      ? '<a class="pager-link pager-link--next" href="' + escapeHtml(next.href) + '">' +
        '<span class="pager-dir">Next (Ch. ' + next.num + ') &rarr;</span>' +
        '<span class="pager-title">' + escapeHtml(next.title) + '</span></a>'
      : '<div class="guide-pager-spacer"></div>';
    pager.innerHTML = prevHtml + nextHtml;
  }
})();
