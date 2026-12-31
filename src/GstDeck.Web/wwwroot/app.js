// Sends a chosen file straight to disk on the server and reports progress.
window.gstDeck = {
    upload: async function (input, url, page) {
        const file = input.files[0];
        if (!file) return;
        const name = file.name;
        try {
            const res = await fetch('/api/token', { credentials: 'same-origin' });
            if (!res.ok) throw new Error('You are signed out. Reload the page and sign in.');
            const token = (await res.json()).token;
            const x = new XMLHttpRequest();
            x.open('POST', url + (url.includes('?') ? '&' : '?') + 'name=' + encodeURIComponent(name));
            x.setRequestHeader('RequestVerificationToken', token);
            x.setRequestHeader('Content-Type', 'application/octet-stream');
            let last = 0;
            x.upload.onprogress = e => { const p = Math.floor(e.loaded * 100 / e.total); if (p !== last) { last = p; page.invokeMethodAsync('Progress', p); } };
            x.onload = () => {
                let r = {};
                try { r = JSON.parse(x.responseText); } catch { }
                if (x.status === 200) page.invokeMethodAsync('Saved', r.id);
                else page.invokeMethodAsync('Failed', r.error || 'The file could not be saved (' + x.status + ').');
            };
            x.onerror = () => page.invokeMethodAsync('Failed', 'The connection was lost. Try again.');
            x.send(file);
        } catch (e) { page.invokeMethodAsync('Failed', e.message); }
        finally { input.value = ''; }
    }
};

// Set-up page for another PC: goes on by itself as soon as this PC trusts the office certificate.
(function () {
    const wait = document.getElementById('connect'), steps = document.getElementById('connect-steps');
    if (!wait) return;
    steps.hidden = true;
    const check = () => fetch(wait.dataset.check, { mode: 'no-cors', cache: 'no-store' }).then(() => location.replace(wait.dataset.open), () => { wait.hidden = true; steps.hidden = false; });
    check();
    window.addEventListener('focus', check);
})();
