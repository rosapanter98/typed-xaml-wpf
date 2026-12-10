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
