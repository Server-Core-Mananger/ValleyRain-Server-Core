(function () {
  "use strict";

  /* ------------------------------------------------------------ 目录筛选 */
  var tocSearch = document.getElementById("toc-search");
  var tocNav = document.getElementById("toc-nav");
  if (tocSearch && tocNav) {
    tocSearch.addEventListener("input", function () {
      var query = tocSearch.value.trim().toLowerCase();
      tocNav.querySelectorAll("a").forEach(function (link) {
        var text = (link.textContent || "").toLowerCase();
        link.hidden = query.length > 0 && text.indexOf(query) === -1;
      });
    });
    tocSearch.addEventListener("keydown", function (event) {
      if (event.key === "Escape") {
        tocSearch.value = "";
        tocNav.querySelectorAll("a").forEach(function (link) { link.hidden = false; });
      }
    });
    document.addEventListener("keydown", function (event) {
      var tag = (event.target && event.target.tagName) || "";
      if (event.key === "/" && tag !== "INPUT" && tag !== "TEXTAREA" && tag !== "SELECT") {
        event.preventDefault();
        tocSearch.focus();
      }
    });
  }

  /* ------------------------------------------------------------ 代码复制 */
  document.querySelectorAll("main pre").forEach(function (pre) {
    if (pre.parentElement && pre.parentElement.classList.contains("code-wrap")) return;
    var wrap = document.createElement("div");
    wrap.className = "code-wrap";
    pre.parentNode.insertBefore(wrap, pre);
    wrap.appendChild(pre);

    var button = document.createElement("button");
    button.type = "button";
    button.className = "copy-btn";
    button.textContent = "复制";
    button.setAttribute("aria-label", "复制代码");
    wrap.appendChild(button);

    button.addEventListener("click", function () {
      var code = pre.querySelector("code");
      var text = code ? code.textContent : pre.textContent;
      var done = function () {
        button.textContent = "已复制";
        setTimeout(function () { button.textContent = "复制"; }, 1400);
      };
      if (navigator.clipboard && navigator.clipboard.writeText) {
        navigator.clipboard.writeText(text).then(done, done);
      } else {
        var area = document.createElement("textarea");
        area.value = text;
        area.style.position = "fixed";
        area.style.opacity = "0";
        document.body.appendChild(area);
        area.select();
        try { document.execCommand("copy"); } catch (e) { /* ignore */ }
        area.remove();
        done();
      }
    });
  });

  /* ------------------------------------------------------------ 滚动高亮目录 */
  var tocLinks = Array.prototype.slice.call(document.querySelectorAll("#toc-nav a"));
  var sections = tocLinks
    .map(function (link) { return document.querySelector(link.getAttribute("href")); })
    .filter(Boolean);
  var byId = {};
  tocLinks.forEach(function (link) {
    byId[(link.getAttribute("href") || "").replace("#", "")] = link;
  });

  if ("IntersectionObserver" in window && sections.length) {
    var observer = new IntersectionObserver(function (entries) {
      entries.forEach(function (entry) {
        if (!entry.isIntersecting) return;
        tocLinks.forEach(function (link) { link.classList.remove("active"); });
        var active = byId[entry.target.id];
        if (active) active.classList.add("active");
      });
    }, { rootMargin: "-20% 0px -70% 0px", threshold: 0 });
    sections.forEach(function (section) { observer.observe(section); });
  }

  /* ------------------------------------------------------------ 回到顶部 */
  var backTop = document.createElement("button");
  backTop.type = "button";
  backTop.className = "back-top";
  backTop.textContent = "↑";
  backTop.setAttribute("aria-label", "回到顶部");
  document.body.appendChild(backTop);
  backTop.addEventListener("click", function () {
    window.scrollTo({ top: 0, behavior: "smooth" });
  });
  window.addEventListener("scroll", function () {
    backTop.classList.toggle("show", window.scrollY > 480);
  }, { passive: true });
})();
