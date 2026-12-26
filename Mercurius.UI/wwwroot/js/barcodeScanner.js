// A USB or Bluetooth barcode scanner is a keyboard: it types the code, then usually presses Enter. What gives it away is its speed. So a scan
// can be taken wherever the cursor is, and never stays behind in the box that had it (a quantity, a price, a search).
//   - A page or window that wants scans has a <ScanListener> (Layout/ScanListener.razor); the last one opened gets them. While a window
//     without one is open, nothing is added behind it: the person is asked to close it first.
//   - A form with a box for the code itself (data-scan="field") gets it there, in place of what that box held.
//   - On every other page nothing is touched: the scanner types, as it would anywhere.
// The first few characters come in before it is clear who is typing. They reach the box that has the cursor, and are taken out of it again if it
// was a scanner. A list that reacts to them at once only hears of them when it was a person: otherwise a scan would open it, or choose from it.
(function () {
    const LONGEST_GAP = 100;   // ms between two characters of one scan
    const AVERAGE_GAP = 40;    // ms, over the whole scan. The fastest typists need twice that.
    const SHORTEST = 4;        // characters: some SKUs have no more
    const FIRST = 3;           // characters that still reach the box, before it is clear that a scanner is typing
    const QUIET = 60;          // ms, twice in a row: the end, for a scanner that presses nothing after the code
    const AFTER = 200;         // ms in which an Enter still belongs to the scan before it
    const SUGGESTS = '.mud-autocomplete';  // a box with a list that opens while someone types
    const CHOOSES = '.mud-select';         // a drop-down, which goes to the entry that starts with what is typed

    const listeners = [];
    const taken = new Set();   // keys whose release is kept from the page too
    let scan = null;           // the characters coming in now
    let ended = -Infinity;     // when the last scan did
    let timer = 0;

    const isBox = (element) => element instanceof HTMLInputElement || element instanceof HTMLTextAreaElement;
    const isIn = (element, what) => element instanceof Element && element.closest(what) !== null;
    const isFast = (s) => s.last - s.first <= AVERAGE_GAP * (s.code.length - 1);

    // Who gets what is typed from here on, or null: nobody asked for scans.
    function receiver() {
        const windows = document.querySelectorAll('.mud-dialog');
        const front = windows.length ? windows[windows.length - 1] : null;
        const box = [...(front ?? document).querySelectorAll('[data-scan="field"]')].find((b) => !b.readOnly && !b.disabled && b.offsetParent);
        if (box) return { box };
        const here = listeners.filter((l) => l.element.isConnected);
        if (!here.length) return null;
        const found = here.filter((l) => l.element.closest('.mud-dialog') === front).pop();
        return found ? { page: found.page } : { page: here[here.length - 1].page, covered: true };
    }

    function take(e) {
        e.preventDefault();
        e.stopImmediatePropagation();
        taken.add(e.code || e.key);
    }

    function onKeyDown(e) {
        if (!e.isTrusted) return; // given back by this script
        if (!e.key || e.key === 'Shift' || e.key === 'CapsLock') return; // part of a capital letter
        const ends = e.key === 'Enter' || e.key === 'Tab';
        const types = e.key.length === 1 && !e.ctrlKey && !e.altKey && !e.metaKey && !e.isComposing;
        if (e.repeat || (!ends && !types)) return stop();

        if (ends) {
            if (scan && e.timeStamp - scan.last <= LONGEST_GAP && scan.code.length >= SHORTEST && isFast(scan)) {
                take(e);
                finish(e.timeStamp);
            } else if (!scan && e.timeStamp - ended <= AFTER) {
                take(e);
            } else {
                stop();
            }
            return;
        }

        if (!scan || e.timeStamp - scan.last > LONGEST_GAP) {
            stop();
            const to = receiver();
            if (!to) return;
            scan = { to, code: '', held: '', keys: [], first: e.timeStamp, last: e.timeStamp, boxes: new Map(), unheard: new Set() };
        }
        scan.code += e.key;
        scan.last = e.timeStamp;
        if (!isFast(scan)) {
            giveBack(scan);
        } else if (!isBox(e.target) && isIn(e.target, CHOOSES)) {
            take(e);
            scan.keys.push({ target: e.target, key: e.key, code: e.code });
        } else if (scan.code.length > FIRST) {
            take(e);
            scan.held += e.key;
        }
        if (isBox(e.target) && !scan.boxes.has(e.target)) scan.boxes.set(e.target, e.target.value);
        waitForMore();
    }

    function onInput(e) {
        if (!scan || !e.isTrusted || !isFast(scan) || !scan.boxes.has(e.target) || !isIn(e.target, SUGGESTS)) return;
        e.stopImmediatePropagation();
        scan.unheard.add(e.target);
    }

    function onKeyUp(e) {
        if (!taken.delete(e.code || e.key)) return;
        e.preventDefault();
        e.stopImmediatePropagation();
    }

    // Someone who clicks is done typing: what they typed has to arrive before the click does. A tap in the middle of a scan leaves it whole.
    function onPointerDown(e) {
        if (scan && e.timeStamp - scan.last > AVERAGE_GAP) stop();
    }

    function waitForMore() {
        clearTimeout(timer);
        // Twice, because a busy page runs a late timer before the characters that are still waiting.
        timer = setTimeout(() => { timer = setTimeout(isQuiet, QUIET); }, QUIET);
    }

    function isQuiet() {
        if (scan && /^\d{8,}$/.test(scan.code) && isFast(scan)) finish(scan.last + 2 * QUIET);
        else stop();
    }

    // It was a person after all.
    function stop() {
        clearTimeout(timer);
        const typed = scan;
        scan = null;
        if (typed) giveBack(typed);
    }

    function giveBack(typed) {
        const { keys, unheard, held, boxes } = typed;
        Object.assign(typed, { keys: [], unheard: new Set(), held: '' });
        for (const { target, key, code } of keys) target.dispatchEvent(new KeyboardEvent('keydown', { key, code, bubbles: true, cancelable: true }));
        for (const box of unheard) box.dispatchEvent(new Event('input', { bubbles: true }));
        if (held && boxes.has(document.activeElement)) document.execCommand('insertText', false, held);
    }

    function finish(at) {
        clearTimeout(timer);
        const { to, code, boxes, unheard } = scan;
        scan = null;
        ended = at;
        for (const [box, before] of boxes) {
            if (unheard.has(box)) box.value = before;
            else if (box.value !== before) write(box, before);
        }
        if (to.box) {
            to.box.focus();
            write(to.box, code);
            return;
        }
        if (!to.covered) document.querySelector('.mud-popover-provider > .mud-overlay')?.click(); // closes a list that is open, like a click next to it
        to.page.invokeMethodAsync(to.covered ? 'OnCoveredAsync' : 'OnScannedAsync', code).catch(() => { /* the page was just left */ });
    }

    // "change" too: without it, what someone typed before the scan would never reach a box that is read when it is left.
    function write(box, value) {
        box.value = value;
        box.dispatchEvent(new Event('input', { bubbles: true }));
        box.dispatchEvent(new Event('change', { bubbles: true }));
    }

    window.addEventListener('keydown', onKeyDown, true);
    window.addEventListener('keyup', onKeyUp, true);
    window.addEventListener('input', onInput, true);
    window.addEventListener('pointerdown', onPointerDown, true);

    window.mercuriusScanner = {
        listen(id, element, page) {
            listeners.push({ id, element, page });
        },
        stop(id) {
            const at = listeners.findIndex((l) => l.id === id);
            if (at >= 0) listeners.splice(at, 1);
        }
    };
})();
