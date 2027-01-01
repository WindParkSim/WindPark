/* WindPark (windparksim.com): Lightweight Vanilla JS Interactions */

(function () {
  "use strict";

  // 1. Accessible Header Dropdown ("Explore") & Mobile Drawer
  const dropButtons = Array.from(document.querySelectorAll("[data-dropdown-toggle]"));

  function closeAllDropdowns() {
    dropButtons.forEach(function (btn) {
      const id = btn.getAttribute("aria-controls");
      const panel = id ? document.getElementById(id) : null;
      btn.setAttribute("aria-expanded", "false");
      if (panel) {
        panel.hidden = true;
      }
    });
  }

  dropButtons.forEach(function (btn) {
    const id = btn.getAttribute("aria-controls");
    const panel = id ? document.getElementById(id) : null;
    if (!panel) {
      return;
    }

    btn.addEventListener("click", function (event) {
      event.stopPropagation();
      const willOpen = btn.getAttribute("aria-expanded") !== "true";
      closeAllDropdowns();
      btn.setAttribute("aria-expanded", willOpen ? "true" : "false");
      panel.hidden = !willOpen;
    });
  });

  document.addEventListener("click", function (event) {
    if (!event.target.closest(".nav-dropdown")) {
      closeAllDropdowns();
    }
  });

  document.addEventListener("keydown", function (event) {
    if (event.key === "Escape") {
      closeAllDropdowns();
    }
  });

  const mobileToggle = document.querySelector("[data-mobile-menu-toggle]");
  const mobileDrawer = document.getElementById("mobile-drawer");
  if (mobileToggle && mobileDrawer) {
    mobileToggle.addEventListener("click", function () {
      const willOpen = mobileToggle.getAttribute("aria-expanded") !== "true";
      mobileToggle.setAttribute("aria-expanded", willOpen ? "true" : "false");
      mobileDrawer.hidden = !willOpen;
    });
  }

  // 2. GTM Download Event Tracking (Direct Windows 11 ZIP Links)
  document.querySelectorAll("[data-download-zip]").forEach(function (el) {
    el.addEventListener("click", function () {
      window.dataLayer = window.dataLayer || [];
      window.dataLayer.push({
        event: "download_windows_zip",
        release_version: "v0.8.1-playtest",
        link_location: el.getAttribute("data-download-location") || "unknown",
        file_name: "WindPark-v0.8.1-playtest-win-x64.zip"
      });
    });
  });

  // 3. Interactive 5-Stage Horizontal Plant Stepper (Home Page)
  document.querySelectorAll("[data-stepper]").forEach(function (stepper) {
    const tabs = Array.from(stepper.querySelectorAll('[role="tab"]'));
    const panels = Array.from(stepper.querySelectorAll('[role="tabpanel"]'));

    function activate(nextTab, moveFocus) {
      tabs.forEach(function (tab) {
        const active = tab === nextTab;
        tab.setAttribute("aria-selected", active ? "true" : "false");
        tab.setAttribute("tabindex", active ? "0" : "-1");
      });
      const targetId = nextTab.getAttribute("aria-controls");
      panels.forEach(function (panel) {
        panel.hidden = panel.id !== targetId;
      });
      if (moveFocus) {
        nextTab.focus();
      }
    }

    tabs.forEach(function (tab, index) {
      tab.addEventListener("click", function () {
        activate(tab, false);
      });
      tab.addEventListener("keydown", function (event) {
        if (event.key === "ArrowRight") {
          event.preventDefault();
          activate(tabs[(index + 1) % tabs.length], true);
        } else if (event.key === "ArrowLeft") {
          event.preventDefault();
          activate(tabs[(index - 1 + tabs.length) % tabs.length], true);
        } else if (event.key === "Home") {
          event.preventDefault();
          activate(tabs[0], true);
        } else if (event.key === "End") {
          event.preventDefault();
          activate(tabs[tabs.length - 1], true);
        }
      });
    });

    stepper.querySelectorAll("[data-stepper-step]").forEach(function (btn) {
      btn.addEventListener("click", function () {
        const dir = Number(btn.getAttribute("data-stepper-step")) || 1;
        const current = tabs.findIndex(function (t) {
          return t.getAttribute("aria-selected") === "true";
        });
        activate(tabs[(current + dir + tabs.length) % tabs.length], false);
      });
    });
  });

  // 4. Interactive Dark / Warm / Light 3-Stage Comparison Pan (more.html)
  document.querySelectorAll("[data-theme-compare]").forEach(function (compare) {
    const darkOverlay = compare.querySelector("[data-compare-dark]");
    const warmOverlay = compare.querySelector("[data-compare-warm]");
    const seamDark = compare.querySelector("[data-compare-seam-dark]");
    const seamWarm = compare.querySelector("[data-compare-seam-warm]");
    const badgeDark = compare.querySelector("[data-badge-dark]");
    const badgeWarm = compare.querySelector("[data-badge-warm]");
    const badgeLight = compare.querySelector("[data-badge-light]");
    const handle = compare.querySelector("[data-compare-handle]");
    const range = compare.querySelector("[data-compare-range]");
    if (!darkOverlay || !warmOverlay || !handle || !range) {
      return;
    }

    function setPercent(pct) {
      const p = Math.max(0, Math.min(100, pct));
      const warmHalf = 17;
      const center = -warmHalf + (1 + (2 * warmHalf) / 100) * p;
      const darkEnd = Math.max(0, Math.min(100, center - warmHalf));
      const warmEnd = Math.max(0, Math.min(100, center + warmHalf));

      darkOverlay.style.clipPath = "inset(0 " + (100 - darkEnd).toFixed(2) + "% 0 0)";
      warmOverlay.style.clipPath = "inset(0 " + (100 - warmEnd).toFixed(2) + "% 0 0)";

      if (seamDark) {
        seamDark.style.left = darkEnd.toFixed(2) + "%";
        seamDark.style.opacity = darkEnd <= 0.5 || darkEnd >= 99.5 ? "0" : "0.85";
      }
      if (seamWarm) {
        seamWarm.style.left = warmEnd.toFixed(2) + "%";
        seamWarm.style.opacity = warmEnd <= 0.5 || warmEnd >= 99.5 ? "0" : "0.85";
      }

      handle.style.left = Math.max(3, Math.min(97, p)).toFixed(2) + "%";

      if (badgeDark) {
        badgeDark.style.opacity = darkEnd >= 10 ? "1" : "0";
      }
      if (badgeLight) {
        badgeLight.style.opacity = (100 - warmEnd) >= 10 ? "1" : "0";
      }
      if (badgeWarm) {
        const warmWidth = warmEnd - darkEnd;
        badgeWarm.style.left = ((darkEnd + warmEnd) / 2).toFixed(2) + "%";
        badgeWarm.style.opacity = warmWidth >= 10 ? "1" : "0";
      }

      range.value = String(Math.round(p));
    }

    range.addEventListener("input", function () {
      setPercent(Number(range.value));
    });
    setPercent(range.value === "" ? 50 : Number(range.value));
  });

  // 5. Client-Side Search & Filter (features.html Spec Index)
  const featureSearch = document.querySelector("[data-feature-search]");
  if (featureSearch) {
    const zones = Array.from(document.querySelectorAll("[data-feature-zone]"));
    const allCards = Array.from(document.querySelectorAll("[data-feature-card]"));
    const countLabel = document.querySelector("[data-feature-count]");
    const emptyState = document.querySelector("[data-feature-empty]");
    const clearBtn = document.querySelector("[data-feature-clear]");

    function applyFeatureFilter() {
      const q = featureSearch.value.trim().toLowerCase();
      let visible = 0;

      zones.forEach(function (zone) {
        const cards = Array.from(zone.querySelectorAll("[data-feature-card]"));
        const zoneTitle = (zone.getAttribute("data-zone-title") || "").toLowerCase();
        let zoneCount = 0;
        cards.forEach(function (card) {
          const match = !q || card.textContent.toLowerCase().indexOf(q) !== -1 || zoneTitle.indexOf(q) !== -1;
          card.hidden = !match;
          if (match) {
            zoneCount += 1;
            visible += 1;
          }
        });
        zone.hidden = zoneCount === 0;
      });

      if (countLabel) {
        countLabel.textContent = q
          ? "Showing " + visible + " of " + allCards.length + " capabilities"
          : allCards.length + " capabilities across " + zones.length + " domains";
      }
      if (emptyState) {
        emptyState.hidden = visible > 0;
      }
      if (clearBtn) {
        clearBtn.hidden = !q;
      }
    }

    featureSearch.addEventListener("input", applyFeatureFilter);
    if (clearBtn) {
      clearBtn.addEventListener("click", function () {
        featureSearch.value = "";
        applyFeatureFilter();
        featureSearch.focus();
      });
    }
    applyFeatureFilter();
  }

  // 6. Client-Side Search, Category Chips & A-Z Jump Bar (glossary.html)
  const glossarySearch = document.querySelector("[data-glossary-search]");
  const glossaryChips = Array.from(document.querySelectorAll("[data-glossary-chip]"));
  const glossaryAzBtns = Array.from(document.querySelectorAll("[data-glossary-az]"));
  const glossaryClear = document.querySelector("[data-glossary-clear]");
  if (glossarySearch || glossaryChips.length > 0 || glossaryAzBtns.length > 0) {
    const terms = Array.from(document.querySelectorAll("[data-glossary-term]"));
    const countLabel = document.querySelector("[data-glossary-count]");
    const emptyState = document.querySelector("[data-glossary-empty]");
    let activeCat = "ALL";
    let activeLetter = "ALL";

    // Disable A-Z buttons that have no terms in the glossary dataset
    if (glossaryAzBtns.length > 0) {
      const presentLetters = new Set();
      terms.forEach(function (card) {
        const heading = card.querySelector("h3");
        const first = (card.getAttribute("data-glossary-letter") || (heading ? heading.textContent.trim().charAt(0) : "")).toUpperCase();
        if (first) {
          presentLetters.add(first);
        }
      });
      glossaryAzBtns.forEach(function (btn) {
        const letter = (btn.getAttribute("data-glossary-az") || "ALL").toUpperCase();
        if (letter !== "ALL" && !presentLetters.has(letter)) {
          btn.disabled = true;
        }
      });
    }

    function applyGlossaryFilter() {
      const q = glossarySearch ? glossarySearch.value.trim().toLowerCase() : "";
      let visible = 0;

      terms.forEach(function (card) {
        const cat = card.getAttribute("data-glossary-cat") || "";
        const heading = card.querySelector("h3");
        const letter = (card.getAttribute("data-glossary-letter") || (heading ? heading.textContent.trim().charAt(0) : "")).toUpperCase();
        const catOk = activeCat === "ALL" || cat === activeCat;
        const letterOk = activeLetter === "ALL" || letter === activeLetter;
        const textOk = !q || card.textContent.toLowerCase().indexOf(q) !== -1;
        const show = catOk && letterOk && textOk;
        card.hidden = !show;
        if (show) {
          visible += 1;
        }
      });

      if (countLabel) {
        countLabel.textContent = "Showing " + visible + " of " + terms.length + " terms";
      }
      if (emptyState) {
        emptyState.hidden = visible > 0;
      }
      if (glossaryClear) {
        glossaryClear.hidden = !q && activeCat === "ALL" && activeLetter === "ALL";
      }
    }

    if (glossarySearch) {
      glossarySearch.addEventListener("input", applyGlossaryFilter);
    }
    glossaryChips.forEach(function (chip) {
      chip.addEventListener("click", function () {
        activeCat = chip.getAttribute("data-glossary-chip") || "ALL";
        glossaryChips.forEach(function (c) {
          c.setAttribute("aria-pressed", c === chip ? "true" : "false");
        });
        applyGlossaryFilter();
      });
    });
    glossaryAzBtns.forEach(function (btn) {
      btn.addEventListener("click", function () {
        activeLetter = (btn.getAttribute("data-glossary-az") || "ALL").toUpperCase();
        glossaryAzBtns.forEach(function (b) {
          b.setAttribute("aria-pressed", b === btn ? "true" : "false");
        });
        applyGlossaryFilter();
      });
    });
    if (glossaryClear) {
      glossaryClear.addEventListener("click", function () {
        if (glossarySearch) {
          glossarySearch.value = "";
        }
        activeCat = "ALL";
        activeLetter = "ALL";
        glossaryChips.forEach(function (c) {
          c.setAttribute("aria-pressed", c.getAttribute("data-glossary-chip") === "ALL" ? "true" : "false");
        });
        glossaryAzBtns.forEach(function (b) {
          b.setAttribute("aria-pressed", b.getAttribute("data-glossary-az") === "ALL" ? "true" : "false");
        });
        applyGlossaryFilter();
        if (glossarySearch) {
          glossarySearch.focus();
        }
      });
    }
    applyGlossaryFilter();

    // Highlight and scroll to #term-<slug> deep links arriving from the WindPark Guide
    function highlightGlossaryHash() {
      const hash = window.location.hash ? window.location.hash.slice(1) : "";
      if (!hash || hash.indexOf("term-") !== 0) {
        return;
      }
      const target = document.getElementById(hash);
      if (!target || !target.hasAttribute("data-glossary-term")) {
        return;
      }
      if (target.hidden) {
        if (glossarySearch) { glossarySearch.value = ""; }
        activeCat = "ALL";
        activeLetter = "ALL";
        glossaryChips.forEach(function (c) {
          c.setAttribute("aria-pressed", c.getAttribute("data-glossary-chip") === "ALL" ? "true" : "false");
        });
        glossaryAzBtns.forEach(function (b) {
          b.setAttribute("aria-pressed", b.getAttribute("data-glossary-az") === "ALL" ? "true" : "false");
        });
        applyGlossaryFilter();
      }
      terms.forEach(function (c) { c.classList.remove("is-highlighted"); });
      target.classList.add("is-highlighted");
      target.scrollIntoView({ behavior: "smooth", block: "center" });
    }
    highlightGlossaryHash();
    window.addEventListener("hashchange", highlightGlossaryHash);
  }

  // 7. Full-Resolution Screenshot Lightbox
  const lightbox = document.getElementById("lightbox");
  const lightboxImg = document.getElementById("lightbox-img");
  const lightboxTitle = document.getElementById("lightbox-title");
  const lightboxCaption = document.getElementById("lightbox-caption");
  const lightboxClose = document.getElementById("lightbox-close");
  const lightboxPrev = document.getElementById("lightbox-prev");
  const lightboxNext = document.getElementById("lightbox-next");
  const lightboxCounter = document.getElementById("lightbox-counter");

  if (!lightbox || !lightboxImg) {
    return;
  }

  const triggers = Array.from(document.querySelectorAll("[data-lightbox-src]"));
  const gallery = [];
  const srcToIndex = new Map();

  triggers.forEach(function (el) {
    const src = el.getAttribute("data-lightbox-src");
    if (!src || srcToIndex.has(src)) {
      return;
    }
    srcToIndex.set(src, gallery.length);
    gallery.push({
      src: src,
      title: el.getAttribute("data-lightbox-title") || "WindPark SCADA Screenshot",
      caption: el.getAttribute("data-lightbox-caption") || ""
    });
  });

  let activeIndex = 0;
  let lastFocused = null;

  function renderLightbox(index) {
    if (gallery.length === 0) {
      return;
    }
    activeIndex = (index + gallery.length) % gallery.length;
    const item = gallery[activeIndex];
    lightboxImg.src = item.src;
    lightboxImg.alt = item.title;
    lightboxTitle.textContent = item.title;
    lightboxCaption.textContent = item.caption;
    if (lightboxCounter) {
      lightboxCounter.textContent = (activeIndex + 1) + " / " + gallery.length;
    }
  }

  function openLightbox(src, opener) {
    lastFocused = opener || document.activeElement;
    renderLightbox(srcToIndex.has(src) ? srcToIndex.get(src) : 0);
    lightbox.hidden = false;
    document.body.style.overflow = "hidden";
    if (lightboxClose) {
      lightboxClose.focus();
    }
  }

  function closeLightbox() {
    lightbox.hidden = true;
    document.body.style.overflow = "";
    if (lastFocused && typeof lastFocused.focus === "function") {
      lastFocused.focus();
    }
  }

  triggers.forEach(function (el) {
    el.addEventListener("click", function () {
      openLightbox(el.getAttribute("data-lightbox-src"), el);
    });
  });

  if (lightboxClose) {
    lightboxClose.addEventListener("click", closeLightbox);
  }
  if (lightboxPrev) {
    lightboxPrev.addEventListener("click", function () {
      renderLightbox(activeIndex - 1);
    });
  }
  if (lightboxNext) {
    lightboxNext.addEventListener("click", function () {
      renderLightbox(activeIndex + 1);
    });
  }

  lightbox.addEventListener("click", function (event) {
    if (event.target === lightbox) {
      closeLightbox();
    }
  });

  document.addEventListener("keydown", function (event) {
    if (lightbox.hidden) {
      return;
    }
    if (event.key === "Escape") {
      event.preventDefault();
      closeLightbox();
    } else if (event.key === "ArrowLeft") {
      event.preventDefault();
      renderLightbox(activeIndex - 1);
    } else if (event.key === "ArrowRight") {
      event.preventDefault();
      renderLightbox(activeIndex + 1);
    }
  });
})();

// 8. Client-Side Search Filter (changelog.html)
(function () {
  "use strict";

  const searchInput = document.querySelector("[data-changelog-search]");
  if (!searchInput) {
    return;
  }

  const entries = Array.from(document.querySelectorAll("[data-changelog-entry]"));
  const countLabel = document.querySelector("[data-changelog-count]");
  const emptyState = document.querySelector("[data-changelog-empty]");
  const clearBtn = document.querySelector("[data-changelog-clear]");

  function applyChangelogFilter() {
    const q = searchInput.value.trim().toLowerCase();
    let visible = 0;

    entries.forEach(function (entry) {
      const match = !q || entry.textContent.toLowerCase().indexOf(q) !== -1;
      entry.hidden = !match;
      if (match) {
        visible += 1;
      }
    });

    if (countLabel) {
      countLabel.textContent = q
        ? "Showing " + visible + " of " + entries.length + " release entries"
        : entries.length + " release entries";
    }
    if (emptyState) {
      emptyState.hidden = visible > 0;
    }
    if (clearBtn) {
      clearBtn.hidden = !q;
    }
  }

  searchInput.addEventListener("input", applyChangelogFilter);
  if (clearBtn) {
    clearBtn.addEventListener("click", function () {
      searchInput.value = "";
      applyChangelogFilter();
      searchInput.focus();
    });
  }
  applyChangelogFilter();
})();
