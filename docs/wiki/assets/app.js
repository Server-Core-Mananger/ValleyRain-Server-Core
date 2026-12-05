(function () {
  "use strict";

  /* ------------------------------------------------------------ 主题 */
  var THEME_KEY = "valleyserver-wiki-theme";
  var root = document.documentElement;
  var themeBtn = document.getElementById("theme-toggle");
  var saved = null;
  try { saved = localStorage.getItem(THEME_KEY); } catch (e) { /* 忽略隐私模式错误 */ }
  if (saved === "light" || saved === "dark") {
    root.setAttribute("data-theme", saved);
  }
  updateThemeButton();

  if (themeBtn) {
    themeBtn.addEventListener("click", function () {
      var next = root.getAttribute("data-theme") === "light" ? "dark" : "light";
      root.setAttribute("data-theme", next);
      try { localStorage.setItem(THEME_KEY, next); } catch (e) { /* 忽略 */ }
      updateThemeButton();
    });
  }

  function updateThemeButton() {
    if (!themeBtn) return;
    var light = root.getAttribute("data-theme") === "light";
    themeBtn.textContent = light ? "暗色" : "亮色";
    themeBtn.setAttribute("aria-label", light ? "切换到暗色主题" : "切换到亮色主题");
  }

  /* ------------------------------------------------------------ 移动端导航 */
  var navToggle = document.getElementById("nav-toggle");
  if (navToggle) {
    navToggle.addEventListener("click", function () {
      var open = document.body.classList.toggle("nav-open");
      navToggle.textContent = open ? "关闭" : "菜单";
      navToggle.setAttribute("aria-expanded", open ? "true" : "false");
    });
    document.querySelectorAll(".sidebar a").forEach(function (link) {
      link.addEventListener("click", function () {
        document.body.classList.remove("nav-open");
        navToggle.textContent = "菜单";
        navToggle.setAttribute("aria-expanded", "false");
      });
    });
  }

  /* ------------------------------------------------------------ 当前页导航 */
  var here = location.pathname.split("/").pop() || "index.html";
  document.querySelectorAll(".sidebar-nav a").forEach(function (link) {
    var href = (link.getAttribute("href") || "").split("#")[0];
    if (href && href === here) link.classList.add("active");
  });

  /* ------------------------------------------------------------ 命令搜索与筛选 */
  var searchInput = document.getElementById("command-search");
  if (!searchInput) return;

  var rows = Array.prototype.slice.call(document.querySelectorAll("tr[data-perm]"));
  var groups = Array.prototype.slice.call(document.querySelectorAll(".command-group"));
  var permFilter = document.getElementById("perm-filter");
  var resultCount = document.getElementById("result-count");
  var emptyState = document.getElementById("empty-state");

  searchInput.addEventListener("input", applyFilter);
  if (permFilter) permFilter.addEventListener("change", applyFilter);
  searchInput.addEventListener("keydown", function (event) {
    if (event.key === "Escape") {
      searchInput.value = "";
      applyFilter();
    }
  });

  document.addEventListener("keydown", function (event) {
    var tag = (event.target && event.target.tagName) || "";
    if (event.key === "/" && tag !== "INPUT" && tag !== "TEXTAREA" && tag !== "SELECT") {
      event.preventDefault();
      searchInput.focus();
    }
  });

  function applyFilter() {
    var query = searchInput.value.trim().toLowerCase();
    var perm = permFilter ? permFilter.value : "all";
    var visible = 0;

    rows.forEach(function (row) {
      var haystack = row.getAttribute("data-search") || "";
      var okPerm = perm === "all" || row.getAttribute("data-perm") === perm;
      var okQuery = !query || haystack.indexOf(query) !== -1;
      var ok = okPerm && okQuery;
      row.hidden = !ok;
      if (ok) visible++;
    });

    groups.forEach(function (group) {
      var shown = group.querySelectorAll("tr[data-perm]:not([hidden])").length;
      group.hidden = shown === 0;
    });

    if (resultCount) {
      resultCount.textContent = visible === rows.length ? rows.length + " 条" : "显示 " + visible + " / " + rows.length + " 条";
    }
    if (emptyState) emptyState.classList.toggle("show", visible === 0);
  }

  applyFilter();
})();
