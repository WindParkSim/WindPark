/* WindPark Promotional Sheet: Progressive Interactive Controls (Tabs & Lightbox) */

(function () {
  "use strict";

  // 1. Interactive Control-Room Dialog Tabs
  const tabList = document.querySelector("[data-showcase-tabs]");
  if (tabList) {
    const tabs = Array.from(tabList.querySelectorAll('[role="tab"]'));
    const panels = Array.from(document.querySelectorAll("[data-showcase-panel]"));

    function activateTab(nextTab, moveFocus) {
      tabs.forEach(function (tab) {
        const isSelected = tab === nextTab;
        tab.setAttribute("aria-selected", isSelected ? "true" : "false");
        tab.setAttribute("tabindex", isSelected ? "0" : "-1");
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
        activateTab(tab, false);
      });

      tab.addEventListener("keydown", function (event) {
        if (event.key === "ArrowRight") {
          event.preventDefault();
          activateTab(tabs[(index + 1) % tabs.length], true);
        } else if (event.key === "ArrowLeft") {
          event.preventDefault();
          activateTab(tabs[(index - 1 + tabs.length) % tabs.length], true);
        } else if (event.key === "Home") {
          event.preventDefault();
          activateTab(tabs[0], true);
        } else if (event.key === "End") {
          event.preventDefault();
          activateTab(tabs[tabs.length - 1], true);
        }
      });
    });

    document.querySelectorAll("[data-showcase-step]").forEach(function (btn) {
      btn.addEventListener("click", function () {
        const dir = Number(btn.getAttribute("data-showcase-step")) || 1;
        const currentIndex = tabs.findIndex(function (t) {
          return t.getAttribute("aria-selected") === "true";
        });
        const nextIndex = (currentIndex + dir + tabs.length) % tabs.length;
        activateTab(tabs[nextIndex], false);
      });
    });
  }

  // 2. Full-Resolution Screenshot Lightbox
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
    if (!src) {
      return;
    }
    if (!srcToIndex.has(src)) {
      srcToIndex.set(src, gallery.length);
      gallery.push({
        src: src,
        title: el.getAttribute("data-lightbox-title") || "WindPark SCADA Screenshot",
        caption: el.getAttribute("data-lightbox-caption") || ""
      });
    }
  });

  let activeIndex = 0;
  let lastFocused = null;

  function renderLightbox(index) {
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
    const idx = srcToIndex.has(src) ? srcToIndex.get(src) : 0;
    lastFocused = opener || document.activeElement;
    renderLightbox(idx);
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
