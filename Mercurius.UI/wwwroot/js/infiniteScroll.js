// Infinite scroll for lists: calls back into .NET when the marker under a list comes near the screen.
// Watching the viewport also works inside scrolling containers (an element clipped by its scroller
// doesn't count as visible).
export function observe(element, dotNet) {
    if (!element || typeof IntersectionObserver === 'undefined') return null;
    const observer = new IntersectionObserver(entries => {
        if (entries.some(e => e.isIntersecting)) dotNet.invokeMethodAsync('NearEnd');
    }, { rootMargin: '0px 0px 600px 0px' });
    observer.observe(element);
    return {
        // After more rows render, the marker may still be in view (a tall screen): re-observing makes the
        // observer report it again, so the list keeps filling until the screen is covered.
        recheck: () => { observer.unobserve(element); observer.observe(element); },
        dispose: () => observer.disconnect()
    };
}
