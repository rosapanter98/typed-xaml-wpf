const resetTimers = new WeakMap();
let lastMessage = "";

async function copyCode(button, source) {
    const status = button.nextElementSibling;
    let message;

    try {
        await navigator.clipboard.writeText(source.textContent);
        message = "Copied";
    } catch {
        message = "Select the code to copy";
    }

    clearTimeout(resetTimers.get(status));
    // VoiceOver may omit repeated text from the same live region.
    if (message === lastMessage) message += "\u00a0";
    status.textContent = message;
    lastMessage = message;
    resetTimers.set(status, setTimeout(() => {
        status.textContent = "";
    }, 2200));
}

const copyButtons = document.querySelectorAll('button[command="--copy"]');

if ("commandForElement" in HTMLButtonElement.prototype) {
    document.addEventListener("command", event => {
        if (event.command === "--copy") {
            copyCode(event.source, event.target);
        }
    }, { capture: true });
} else {
    for (const button of copyButtons) {
        button.addEventListener("click", () => {
            const source = document.getElementById(button.getAttribute("commandfor"));
            copyCode(button, source);
        });
    }
}

for (const button of copyButtons) {
    button.hidden = false;
}

// Keep wide examples keyboard-scrollable. Skip the extra tab stop when they fit.
// The static HTML keeps the safe fallback when scripts are unavailable.
if ("ResizeObserver" in window) {
    const overflow = new ResizeObserver(entries => {
        for (const { target } of entries) {
            if (target.scrollWidth > target.clientWidth) target.tabIndex = 0;
            else target.removeAttribute("tabindex");
        }
    });
    for (const block of document.querySelectorAll('pre[tabindex="0"], .guide-table')) {
        overflow.observe(block);
    }
}

const themeToggle = document.getElementById("theme-toggle");
if (themeToggle) {
    const root = document.documentElement;
    const isDark = () => {
        if (root.dataset.theme === "dark") return true;
        if (root.dataset.theme === "light") return false;
        return window.matchMedia("(prefers-color-scheme: dark)").matches;
    };
    const syncLabel = () => {
        const dark = isDark();
        themeToggle.textContent = dark ? "Light" : "Dark";
        themeToggle.setAttribute("aria-label", dark ? "Switch to light mode" : "Switch to dark mode");
    };
    syncLabel();
    themeToggle.hidden = false;
    themeToggle.addEventListener("click", () => {
        const next = isDark() ? "light" : "dark";
        root.dataset.theme = next;
        try { localStorage.setItem("tx-theme", next); } catch { }
        syncLabel();
    });
}

// Keep ordinary links and disclosure controls usable when the search index is unavailable.
const menu = document.querySelector("#guide-nav");
const toggle = document.querySelector(".nav-toggle");
const compact = matchMedia("(max-width: 56rem)");
function setMenu(open) {
    menu.hidden = !open;
    toggle.setAttribute("aria-expanded", String(open));
}

function findTopics(query) {
    // A pasted MSBuild error often contains a file path, a typo and a project name.
    const diagnostic = query.match(/\b(?:(?:TX|WXSG|AXSG)\d{4}|PERF\d{3})\b/i);
    const value = diagnostic ? diagnostic[0].replace(/^WXSG/i, "TX") : query;
    const words = value.toLowerCase().match(/[\p{L}\p{N}]+(?:[.:][\p{L}\p{N}]+)*(?:\+[\p{L}\p{N}.]+)?/gu) ?? [];
    if (!words.length) return [];
    const phrase = words.join(" ");
    const file = phrase.replaceAll(" ", "-") + ".html#";
    const terms = words.filter(word => words.length === 1 || !["is", "the", "in", "a", "to"].includes(word));
    if (!terms.length) return [];
    const results = [];
    for (const [url, guide, heading, text] of guideTopics) {
        const title = heading.toLowerCase();
        const section = guide.toLowerCase();
        const pageMatch = section === phrase || url.startsWith(file);
        let score = title.includes(phrase) ? 10 : 0;
        if (title.split(" ").includes(phrase)) score = 15;
        if (diagnostic && title.endsWith("diagnostics")) score = 40;
        if (title === phrase) score = 100;
        if (pageMatch) score += 15;
        if (!pageMatch && !terms.every(word => {
            if (word.includes(":")) {
                if (!(" " + text + " ").includes(" " + word + " ")) return false;
                const member = word.split(/[.:]/).at(-1);
                if (title.includes(member)) score += 8;
                if (section.includes(member)) score += 4;
                return true;
            }
            const term = word.length > 4 && word.endsWith("s") ? word.slice(0, -1) : word;
            if (title.includes(term)) score += 6;
            else if (section.includes(term)) score += 3;
            else if (!text.includes(term)) return false;
            return true;
        })) continue;
        // Prefer a usage example to a benchmark or incidental diagnostic mention.
        if (url.startsWith("comparison.html#") || url.startsWith("diagnostics.html#")) score -= 15;
        results.push({ url, guide, heading, score });
    }
    return results.sort((a, b) => b.score - a.score);
}

function enableSearch() {
    const search = document.querySelector(".doc-search");
    if (!search || !menu || !toggle) return;
    const field = search.querySelector("input");
    const matches = search.querySelector("ul");
    const status = search.querySelector("[role=status]");
    const key = search.querySelector("kbd");
    if (/Mac/.test(navigator.platform)) key.textContent = "⌘ K";

    let index;
    let openOnLoad = false;
    function loadIndex() {
        if (index) return;
        index = document.createElement("script");
        index.src = "topics.js";
        index.onload = () => {
            showResults();
            if (openOnLoad && document.activeElement === field) matches.querySelector("a")?.click();
            openOnLoad = false;
        };
        index.onerror = () => {
            index = null;
            openOnLoad = false;
            if (field.value.trim()) {
                status.textContent = "Search unavailable. Browse the guides below.";
                setMenu(true);
            }
        };
        document.head.append(index);
    }

    function showResults() {
        const query = field.value.trim();
        matches.replaceChildren();
        status.textContent = "";
        if (!query) {
            setMenu(!compact.matches);
            return;
        }
        setMenu(false);
        if (typeof guideTopics === "undefined") {
            status.textContent = "Loading search…";
            loadIndex();
            return;
        }
        const results = findTopics(query);
        const limit = 8;
        for (const { url, guide, heading } of results.slice(0, limit)) {
            const item = document.createElement("li");
            const link = document.createElement("a");
            link.href = url;
            const label = document.createElement("small");
            label.textContent = guide;
            link.append(label, heading);
            item.append(link);
            matches.append(item);
        }
        status.textContent = results.length === 0 ? "No matches. Try a shorter term or a diagnostic code."
            : results.length > limit ? `Top ${limit} of ${results.length} matches`
            : results.length === 1 ? "1 match" : `${results.length} matches`;
    }

    function resizeMenu() {
        toggle.hidden = !compact.matches;
        if (!field.value.trim()) setMenu(!compact.matches);
    }
    compact.addEventListener("change", resizeMenu);
    toggle.addEventListener("click", () => {
        const open = menu.hidden;
        field.value = "";
        showResults();
        setMenu(open);
    });
    field.addEventListener("focus", loadIndex);
    field.addEventListener("input", () => {
        openOnLoad = false;
        showResults();
    });
    matches.addEventListener("click", event => {
        if (!event.target.closest("a") || event.ctrlKey || event.metaKey || event.shiftKey) return;
        // Leave the link in the document until its default navigation has run.
        setTimeout(() => {
            field.value = "";
            showResults();
        }, 0);
    });
    search.addEventListener("keydown", event => {
        if (event.isComposing || event.keyCode === 229) return;
        if (event.key === "Escape" && field.value) {
            event.preventDefault();
            field.value = "";
            showResults();
            field.focus();
        } else if (event.target === field && event.key === "Enter") {
            event.preventDefault();
            if (typeof guideTopics === "undefined") openOnLoad = Boolean(field.value.trim());
            else matches.querySelector("a")?.click();
        } else if (event.key === "ArrowDown" || event.key === "ArrowUp") {
            const down = event.key === "ArrowDown";
            const item = event.target.closest("li");
            const target = item ? (down ? item.nextElementSibling : item.previousElementSibling)
                : (down ? matches.firstElementChild : matches.lastElementChild);
            if (target || item) {
                event.preventDefault();
                (target?.querySelector("a") ?? field).focus();
            }
        }
    });
    document.addEventListener("keydown", event => {
        if (event.defaultPrevented || event.isComposing || event.keyCode === 229 || event.altKey || event.shiftKey) return;
        if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k") {
            event.preventDefault();
            field.focus();
            field.select();
        }
    });
    search.hidden = false;
    resizeMenu();
    if (field.value) showResults();
}

enableSearch();
