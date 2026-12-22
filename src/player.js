// Controls the official page through its own buttons and media elements. Ads are not touched.
(() => {
  if (window.top !== window || window.__st) return;
  const seen = new Set();
  let volume = null;
  const play = HTMLMediaElement.prototype.play;
  HTMLMediaElement.prototype.play = function () {
    seen.add(this);
    if (volume !== null) this.volume = volume;
    return play.apply(this, arguments);
  };
  const q = s => document.querySelector(s);
  const sc = () => location.hostname.endsWith('soundcloud.com');
  const all = () => [...new Set([...seen, ...document.querySelectorAll('video,audio')])];
  const current = () => all().find(m => !m.paused) || all().find(m => m.currentSrc) || null;

  window.__st = {
    state() {
      const m = current();
      const meta = navigator.mediaSession && navigator.mediaSession.metadata;
      let title = meta && meta.title ? [meta.artist, meta.title].filter(Boolean).join(' — ') : '';
      if (!title && sc()) title = q('.playbackSoundBadge__titleLink')?.title || '';
      if (!title && location.pathname === '/watch') title = document.title.replace(/ - YouTube$/, '');
      return { title, playing: !!m && !m.paused, volume: m ? m.volume : -1 };
    },
    toggle() {
      const b = sc() ? q('.playControls__play') : null;
      if (b) return b.click();
      const m = current();
      if (m) m.paused ? m.play() : m.pause();
    },
    pause() {
      const m = current();
      if (m && !m.paused) this.toggle();
    },
    next() { q(sc() ? '.skipControl__next' : '.ytp-next-button')?.click(); },
    prev() {
      if (sc()) return q('.skipControl__previous')?.click();
      const b = q('.ytp-prev-button');
      if (b && b.offsetParent) b.click(); else history.back();
    },
    setVolume(v) {
      volume = Math.min(1, Math.max(0, v));
      all().forEach(m => { m.volume = volume; if (volume > 0) m.muted = false; });
    }
  };
})();
