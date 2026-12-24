// Backs Mercurius.Client/Services/PwaService.cs and SyncService.cs. Things that only exist in JS:
//   1. Requesting persistent (non-evictable) storage — without this, browsers can silently clear
//      IndexedDB, including unsent offline changes, after a period of inactivity. Not a guarantee,
//      but it's the only lever available (an installed app usually gets it automatically).
//   2. Capturing the browser's install prompt so a button can trigger it — the prompt is only
//      available on demand if we intercept and stash the event beforehand.
//   3. The browser's online/offline signal, passed to SyncService so it syncs the moment the
//      connection is back.
//   4. Asking the service worker to save what this device needs to open offline.
window.mercuriusPwa = {
    deferredInstallPrompt: null,

    async requestPersistentStorage() {
        if (!(navigator.storage && navigator.storage.persist)) return false;
        try {
            const already = await navigator.storage.persisted();
            if (already) return true;
            return await navigator.storage.persist();
        } catch {
            return false;
        }
    },

    isInstalled() {
        return window.matchMedia('(display-mode: standalone)').matches || window.navigator.standalone === true;
    },

    canPromptInstall() {
        return !!window.mercuriusPwa.deferredInstallPrompt;
    },

    async promptInstall() {
        const promptEvent = window.mercuriusPwa.deferredInstallPrompt;
        if (!promptEvent) return 'unavailable';
        promptEvent.prompt();
        const choice = await promptEvent.userChoice;
        window.mercuriusPwa.deferredInstallPrompt = null;
        return choice.outcome; // 'accepted' | 'dismissed'
    },

    isOnline() {
        return navigator.onLine;
    },

    watchConnectivity(dotNetRef) {
        window.addEventListener('online', () => dotNetRef.invokeMethodAsync('OnBrowserConnectivityChanged', true));
        window.addEventListener('offline', () => dotNetRef.invokeMethodAsync('OnBrowserConnectivityChanged', false));
        // A phone stops the app's timers while another app is in front.
        document.addEventListener('visibilitychange', () => { if (!document.hidden) dotNetRef.invokeMethodAsync('OnShownAgain'); });
    },

    // Saves the given pages and every app file this page has loaded, so the app can open offline. Nothing waits for it: a worker
    // that is still installing takes a while, and in a browser that refuses it "ready" never comes.
    warmOfflineCache(pages) {
        if (!('serviceWorker' in navigator)) return;
        navigator.serviceWorker.ready.then(registration => {
            const worker = navigator.serviceWorker.controller || registration.active;
            const assets = performance.getEntriesByType('resource')
                .map(entry => entry.name)
                .filter(name => name.startsWith(location.origin) || /fonts\.(googleapis|gstatic)\.com|cdn\.jsdelivr\.net/.test(name));
            worker?.postMessage({ type: 'warm', pages, assets });
        });
    }
};

// Notifications on this phone or browser (Web Push), for DeviceNotifications.cs.
window.mercuriusNotifications = {
    ownerKey: 'mercurius-notifications', // who turned them on here

    // on | off | blocked | home-screen (an iPhone offers them only to apps on its Home Screen) | unsupported
    async state(userId) {
        if (!('serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window)) {
            const isApple = /iPhone|iPad|iPod/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
            return isApple && !window.mercuriusPwa.isInstalled() ? 'home-screen' : 'unsupported';
        }
        if (Notification.permission === 'denied') return 'blocked';
        const isOn = Notification.permission === 'granted' && localStorage.getItem(this.ownerKey) === userId && await this.subscription();
        return isOn ? 'on' : 'off';
    },

    // Called straight from a tap: browsers only let the question appear right after one, so nothing may come before it.
    async turnOn(key, userId) {
        if (await Notification.requestPermission() !== 'granted') return null;
        const device = await this.subscribe(key);
        localStorage.setItem(this.ownerKey, userId);
        return device;
    },

    // The address this device has now, renewed when the browser dropped it or the server has another key.
    async subscribe(key) {
        const registration = await navigator.serviceWorker.ready;
        let subscription = await registration.pushManager.getSubscription();
        if (subscription && toText(subscription.options.applicationServerKey) !== key) {
            await subscription.unsubscribe();
            subscription = null;
        }
        subscription ??= await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key });
        return this.describe(subscription);
    },

    // Null when notifications aren't on here.
    async current() {
        const subscription = await this.subscription();
        return subscription && this.describe(subscription);
    },

    async turnOff() {
        localStorage.removeItem(this.ownerKey);
        await (await this.subscription())?.unsubscribe();
    },

    owner() {
        return 'Notification' in window && Notification.permission === 'granted' ? localStorage.getItem(this.ownerKey) : null;
    },

    async subscription() {
        const registration = await navigator.serviceWorker?.getRegistration();
        return registration?.pushManager ? await registration.pushManager.getSubscription() : null;
    },

    describe(subscription) {
        return { endpoint: subscription.endpoint, publicKey: toText(subscription.getKey('p256dh')), secret: toText(subscription.getKey('auth')) };
    }
};

// Bytes as base64url, the way the server writes its key.
function toText(bytes) {
    return btoa(String.fromCharCode(...new Uint8Array(bytes))).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

// A notification was tapped while Mercurius was already open (service-worker.js).
navigator.serviceWorker?.addEventListener('message', e => { if (e.data?.type === 'open') Blazor.navigateTo(e.data.url); });

window.addEventListener('beforeinstallprompt', (e) => {
    e.preventDefault();
    window.mercuriusPwa.deferredInstallPrompt = e;
});

// Script errors on this device, for DeviceErrors.cs. Those from before the pages started wait here.
(() => {
    const waiting = [];
    let reporter = null;
    const report = (message, details) => {
        if (reporter) reporter.invokeMethodAsync('OnScriptError', message, details).catch(() => { });
        else if (waiting.length < 20) waiting.push([message, details]);
    };
    // Without an error object it is a picture that didn't load or the browser's own note, not a script of ours.
    window.addEventListener('error', e => { if (e.error) report(String(e.message), String(e.error.stack || '')); });
    window.addEventListener('unhandledrejection', e => report(String(e.reason?.message ?? e.reason), String(e.reason?.stack ?? '')));
    window.mercuriusErrors = {
        watch(dotNetRef) {
            reporter = dotNetRef;
            waiting.splice(0).forEach(([message, details]) => report(message, details));
            return navigator.userAgent;
        }
    };
})();
