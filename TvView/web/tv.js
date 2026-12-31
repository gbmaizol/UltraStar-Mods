// The TV's side of the TV view. While a song is sung, this page plays the song itself, in step with the game's clock, and draws lines and
// words itself; only sung notes and scores travel, and the music video as a row of pictures. In the menus it shows the game's picture and
// plays the game's sound.
//
// All sound comes out of one ordinary <video>. TVs need that: an LG says that Web Audio is running and stays silent, and many TVs can run only
// one player at a time.
'use strict';
(function () {
  function $(id) { return document.getElementById(id); }
  function now() { return performance.now(); }
  function clamp(x, a, b) { return x < a ? a : x > b ? b : x; }
  function median(list) { var s = list.slice().sort(function (a, b) { return a - b; }); return s[s.length >> 1]; }

  var line = null, lastHeard = 0, lostAt = 0, isSilent = false; // isSilent: the line broke off without a word, as Wi-Fi does; the game is probably still there
  var waitsSince = 0, isAlone = false; // isAlone: the page has waited long enough for the game
  var mode = 'menu', from = 'live', song = null; // what is shown (menu, sing) and what is played (live, song)
  var settings = { from: 'tv', delay: 0, words: 0 };
  var count = { frames: 0, pictures: 0, jumps: 0, liveGaps: 0 };

  // ---- hints -------------------------------------------------------------------------------------------------------------------

  var hints = {}, hintTimer = 0;
  function hint(key, text, ms) {
    hints[key] = text;
    var shown = hints.delay || hints.sound || hints.game || '';
    $('hint').textContent = shown;
    $('hint').style.display = shown ? 'block' : 'none';
    if (ms) { clearTimeout(hintTimer); hintTimer = setTimeout(function () { hint(key, ''); }, ms); }
  }

  // ---- the line to the game and its clock --------------------------------------------------------------------------------------

  var pings = [], offset = 0, rtt = 0; // offset: the game's clock minus this page's clock
  function send(message) { if (line && line.readyState === 1) line.send(JSON.stringify(message)); }
  function ping() { send({ t: 'ping', c: now() }); }
  function pong(m) {
    var t = now(), p = { rtt: t - m.c, offset: m.s - (m.c + t) / 2 };
    if (Math.abs(p.offset - offset) > p.rtt / 2 + 50) pings = []; // another game, with another clock
    pings.push(p);
    if (pings.length > 20) pings.shift();
    rtt = Math.min.apply(null, pings.map(function (p) { return p.rtt; }));
    var good = pings.filter(function (p) { return p.rtt < rtt + 1.5; });
    offset = good.reduce(function (sum, p) { return sum + p.offset; }, 0) / good.length;
  }

  function connect() {
    var mine = line = new WebSocket('ws://' + location.host + '/line');
    line.binaryType = 'arraybuffer';
    lastHeard = now();
    line.onopen = function () {
      lostAt = waitsSince = 0; isSilent = isAlone = false;
      for (var i = 0; i < 10; i++) setTimeout(ping, i * 50);
      send({ t: 'hello', agent: navigator.userAgent, width: innerWidth, height: innerHeight, ratio: devicePixelRatio, open: Math.round(now() / 1000), kanji: hasKanji() });
      told = readyFor = ''; tell();
      hint('game', '');
    };
    line.onmessage = function (e) {
      lastHeard = now();
      if (typeof e.data === 'string') { hear(JSON.parse(e.data)); return; }
      var kind = new Uint8Array(e.data, 0, 1)[0];
      if (kind === 3) takeLive(e.data); else showPicture(e.data, kind === 4);
    };
    line.onclose = function () { if (line === mine) lost(); };
  }
  function lost() {
    line = null;
    if (!lostAt) lostAt = now();
    setTimeout(connect, 1000);
  }

  // What this page can do: the game silences the laptop only while the TV is heard.
  var told = '';
  function tell() {
    var text = JSON.stringify({ t: 'state', sound: allowed, plays: isHeard() });
    if (text !== told && line && line.readyState === 1) { told = text; line.send(text); }
  }

  function hear(m) {
    if (m.song && (!song || song.id !== m.song)) return;
    switch (m.t) {
      case 'pong': pong(m); break;
      case 'settings': settings = m; hint('sound', blocked && m.from !== 'laptop' ? 'Press OK for sound' : ''); choose(); break;
      case 'mode':
        mode = m.m;
        if (m.from !== from) { from = m.from; fromAt = now(); }
        if (mode === 'sing') document.body.className = 'sing'; // the menus appear with their first picture
        if (from === 'live') song = null;
        choose();
        break;
      case 'song': if (!song || song.id !== m.id) begin(m); break;
      case 'picture': song.picture = m.url; $('still').src = m.url; showStill(); break;
      case 'film': song.film = m.on; if (!m.on) song.filmShown = false; showStill(); break;
      case 'sound': song.sound = m; drawProgress(); choose(); break;
      case 'volume': song.volume = m.v; break;
      case 'soon': if (hasMemory) load(m.url); break; // somebody stays on this song in the list
      case 'clock':
        var old = song.clock;
        song.clock = m;
        if (old && m.n !== old.n) {
          errors = [];
          if (m.runs) choose();
          if (playing === 'song' && song.sound) followSong();
          if (m.pos < position(now(), old) - 100) forget(m.pos);
        }
        break;
      case 'note': song.players[m.p].row.sing(m); break;
      case 'star': song.players[m.p].row.star(m); break;
      case 'score': song.players[m.p].score = m.v; break;
      case 'rating': song.players[m.p].row.rate(m); break;
    }
  }

  // Position in the song (ms) at a time of this page.
  function position(t, clock) {
    var c = clock || (song && song.clock);
    return !c ? 0 : c.runs ? c.pos + (t + offset - c.at) : c.pos;
  }

  // ---- the player -------------------------------------------------------------------------------------------------------------

  var isTv = /CrKey|SmartTV|SMART-TV|Web0S|NetCast|Tizen|Android TV|BRAVIA|AFT/i.test(navigator.userAgent);
  var TYPE = 'video/webm; codecs="vp8,opus"';
  var video = $('video'), playing = '', source = '', sourceAt = 0, fromAt = 0;
  var blocked = false; // the browser wants a key press before it plays sound
  var allowed = false; // sound comes out

  function quiet() { return blocked || settings.from === 'laptop'; }

  // A TV on which nothing moves starts its screensaver, so a long pause is filled with silence.
  function isLongPause() { return !!(song.clock && !song.clock.runs && stillSince && now() - stillSince > 60000); }

  // Decides what has to be played: the song's file, the game's live sound, or silence. The player never stands still for long, because a TV on
  // which nothing plays starts its screensaver.
  function choose() {
    var what = 'awake', src = '/awake.webm';
    if (line && !quiet()) {
      if (from === 'song' && song && song.sound && song.sound.url && !isLongPause()) { what = 'song'; src = song.sound.url; }
      else if (from === 'live' && hasReel && live.n && (!live.isUsed || source === 'live' + live.n)) { what = 'live'; src = 'live' + live.n; }
      else if (playing !== 'awake' && now() - fromAt < 6000) { // between menus and song the next sound comes in a moment; the player need not change twice
        if (playing === 'song' && from === 'live') video.pause();
        return;
      }
    }
    if (src !== source) {
      source = src; playing = what; sourceAt = now();
      errors = []; error = 0; parked = null; startedAt = stoppedAt = 0; clearTimeout(timer); timer = 0;
      isFilling = what === 'live' && isTv;
      video.pause();
      setRate(1);
      video.muted = quiet();
      video.volume = 1;
      if (what === 'live' || hasMemory) turnTo(what, src);
      else { reel = null; base = firstAt = 0; hasPlayed = false; video.loop = what === 'awake'; video.src = src; }
      if (what === 'song') followSong(); else if (!isFilling) start();
    } else if (playing !== 'song' && video.paused && !isFilling || video.muted !== quiet()) start();
  }
  function start() {
    var silent = quiet(), p;
    video.muted = silent;
    p = video.play();
    if (p) p.then(function () { if (!silent) allowed = true; tell(); }, function (e) {
      if (e.name === 'NotAllowedError' && !quiet()) { blocked = true; allowed = false; hint('sound', 'Press OK for sound'); choose(); }
    });
  }
  video.onerror = function () {
    send({ t: 'error', text: 'player: ' + source + ' ' + (video.error ? video.error.code + ' ' + (video.error.message || '') : '') });
    setTimeout(function () { if (video.error) reload('failed'); }, 500);
  };

  // ---- the reel ---------------------------------------------------------------------------------------------------------------

  // With every new source an LG draws nothing for up to two seconds. So its player gets a single one, a reel without an end. The menus' sound, every
  // song and the silence in between have parts of their own on it, one behind the other, and from one to the next is only a jump.
  var hasReel = !!(window.MediaSource && MediaSource.isTypeSupported(TYPE));
  var reel = null; // { media, buffer, part }; null while the player fetches a file itself
  var base = 0; // the second of the reel at which the present part begins
  function place() { return video.currentTime - base; } // where the player is in its part

  function openReel() {
    var mine = reel = { media: new MediaSource(), buffer: null, part: null }, address = URL.createObjectURL(mine.media);
    mine.media.addEventListener('sourceopen', function () {
      URL.revokeObjectURL(address);
      if (mine.buffer) return;
      mine.media.duration = 90000; // more than a long evening; so the player can be sent to a place whose sound has not come yet
      mine.buffer = mine.media.addSourceBuffer(TYPE);
      mine.buffer.addEventListener('updateend', feed);
      feed();
    });
    base = firstAt = 0;
    hasPlayed = video.loop = false;
    video.src = address;
  }
  function turnTo(what, src) {
    var b = video.buffered, old = reel && reel.part;
    if (!reel || base > 80000) openReel();
    else if (old.queue ? old.isSet : old.next) base = Math.ceil(Math.max(video.currentTime, b.length ? b.end(b.length - 1) : 0, base + (old.next || 0))) + 10; // behind all that lies on it
    reel.part = what === 'live' ? live : { tape: what === 'song' ? load(src) : null, hasHead: false, first: 0, next: 0 };
    reel.part.isUsed = true;
    if (what === 'song') return; // followSong knows the place
    aim = 0;
    if (base) video.currentTime = base + 0.01;
    feed();
  }

  // Does the next step for the present part. One at a time; the end of each step calls it again.
  function feed() {
    var b = reel && reel.buffer, p = reel && reel.part;
    if (!b || b.updating || reel.media.readyState === 'closed' || video.error) return;
    try {
      if (!p.isSet) { b.abort(); b.timestampOffset = base; p.isSet = true; } // the part before may have broken off in the middle of a block
      if (!(p.queue ? feedLive(b, p) : feedFile(b, p)) && video.currentTime - oldest(b) > keepBehind + 10 && parked === null && (playing !== 'song' || startedAt && now() - startedAt > 5000)) clear(b, p, 15);
    } catch (e) {
      if (e.name !== 'QuotaExceededError') { reload(e.name + ' ' + e.message); return; }
      fillAhead = Math.max(6, Math.round(fillAhead * 0.6)); keepBehind = 12; // a TV with little room
      send({ t: 'error', text: 'no room, from now on ' + fillAhead + ' s ahead' });
      if (!clear(b, p, 3) && p.queue) { live.n = 0; askLive(); }
    }
  }
  function oldest(b) { return b.buffered.length ? b.buffered.start(0) : Infinity; }
  function clear(b, p, seconds) { // takes away what lies further behind the player than this, also the parts before
    var to = Math.floor(video.currentTime) - seconds;
    if (oldest(b) > to - 1) return false;
    if (!p.queue) p.first = Math.max(p.first, to - base);
    b.remove(0, to);
    return true;
  }
  function hasSound(at) {
    for (var b = video.buffered, i = 0; i < b.length; i++) if (b.start(i) <= base + at && b.end(i) > base + at + 1) return true;
    return false;
  }

  // ---- the song in memory -----------------------------------------------------------------------------------------------------

  // A TV that fetches a file itself collects six seconds of sound after every jump before it goes on, and an LG was silent for up to four
  // seconds each time. So the page keeps the file in memory and hands it to the player in pieces: from there the player goes on at once.
  var hasMemory = hasReel && !!window.fetch;
  var tapes = []; // the last two files
  var hush = hasMemory ? tapeOf('/awake.webm') : null; // silence
  var aim = 0; // the place (s) around which the player needs the sound
  var fillAhead = 30, keepBehind = 30; // seconds

  function load(url) {
    var tape = tapes.filter(function (it) { return it.url === url; })[0];
    if (tape) return tape;
    tapes.push(tape = tapeOf(url));
    if (tapes.length > 2) tapes.shift();
    return tape;
  }
  function tapeOf(url) {
    var tape = { url: url, bytes: null, size: 0, read: 0, head: 0, time: 0, picture: [], sound: [], fails: 0 };
    fetchRest(tape);
    return tape;
  }
  function fetchRest(tape) {
    function take(data) { tape.bytes.set(data, tape.size); tape.size += data.length; findBlocks(tape); feed(); }
    fetch(tape.url, tape.size ? { headers: { Range: 'bytes=' + tape.size + '-' } } : {}).then(function (answer) {
      if (!answer.ok) throw new Error('answer ' + answer.status);
      if (!tape.bytes) tape.bytes = new Uint8Array(+answer.headers.get('Content-Length'));
      if (!answer.body) return answer.arrayBuffer().then(function (all) { take(new Uint8Array(all)); });
      var reader = answer.body.getReader();
      return (function more() { return reader.read().then(function (part) { if (!part.done) { take(part.value); return more(); } }); })();
    }).then(function () { if (!isWhole(tape)) throw new Error('the end is missing'); }).catch(function (e) {
      if (tape !== hush && tapes.indexOf(tape) < 0) return;
      if (++tape.fails > 20) { tapes = tapes.filter(function (it) { return it !== tape; }); return; } // the next time it is loaded anew
      send({ t: 'error', text: 'loading ' + tape.url + ' from ' + tape.size + ': ' + e.message });
      setTimeout(function () { fetchRest(tape); }, 500);
    });
  }
  function isWhole(tape) { return !!tape.bytes && tape.size === tape.bytes.length; }

  // A WebM file is a row of elements: a kind, a length, the content. Sound and picture lie in it as many short blocks, each with its track and
  // time. They are not quite in order of time, and a MediaSource refuses that. So the page notes the blocks and puts them in order itself.
  function findBlocks(tape) {
    var b = tape.bytes, i, kind, length, end;
    function number(isKind) {
      var n = 1, mask = 0x80, value;
      while (mask && !(b[i] & mask)) { mask >>= 1; n++; }
      if (!mask || i + n > tape.size) return -1;
      value = isKind ? b[i] : b[i] & (mask - 1);
      while (--n) value = value * 256 + b[++i];
      i++;
      return value;
    }
    while (tape.read < tape.size) {
      i = tape.read;
      kind = number(true); length = kind < 0 ? -1 : number(false);
      if (length < 0) return;
      if (kind === 0x1F43B675 && !tape.head) tape.head = tape.read;
      if (kind === 0x18538067 || kind === 0x1F43B675) { tape.read = i; continue; } // all the others are inside these
      end = i + length;
      if (end > tape.size) return; // the rest is still on its way
      tape.read = end;
      if (kind === 0xE7) for (tape.time = 0; i < end; i++) tape.time = tape.time * 256 + b[i];
      if (kind === 0xA3) note(b[i] === 0x81 ? tape.picture : tape.sound, tape.time + ((b[i + 1] << 8 | b[i + 2]) << 16 >> 16));
    }
    // Every block holds 20 ms of sound and follows directly on the one before. But where a song in Ogg Vorbis becomes loud suddenly, a block's time can be
    // 10 ms too late, up to hundreds of times in a song. The browser would cut off 10 ms at each of them, and the sound would run ahead more and more.
    function note(list, at) {
      var off = at - lastTime(list) - 20;
      if (list === tape.sound && list.length && Math.abs(off) > 2 && Math.abs(off) < 15) at -= off;
      list.push({ at: at, from: i, to: end });
    }
  }
  function blockAt(list, time) { // the number of the first block from this time on
    var a = 0, z = list.length, m;
    while (a < z) { m = (a + z) >> 1; if (list[m].at < time) a = m + 1; else z = m; }
    return a;
  }
  function lastTime(list) { return list.length ? list[list.length - 1].at : -1; }

  function isLoaded(at) { // does the part of the song's file that has arrived reach this place (s)?
    var tape = reel && reel.part.tape;
    return !tape || isWhole(tape) || Math.min(lastTime(tape.picture), lastTime(tape.sound)) > at * 1000 + 1000;
  }

  // The blocks between two times (ms), as one cluster. Behind the end of the song, or without a song, they are black pictures and silence.
  function cut(tape, from, to) {
    var blocks = [], size = 18, out, i = 18;
    ['picture', 'sound'].forEach(function (kind) {
      var list = tape ? tape[kind] : [], step = kind === 'sound' ? 20 : 100, end = list.length ? lastTime(list) + step : 0, empty = hush[kind][0];
      list.slice(blockAt(list, from), blockAt(list, to)).forEach(function (it) { blocks.push({ at: it.at, bytes: tape.bytes.subarray(it.from, it.to) }); });
      for (var at = end + Math.max(0, Math.ceil((from - end) / step)) * step; at < to; at += step) blocks.push({ at: at, bytes: hush.bytes.subarray(empty.from, empty.to) });
    });
    blocks.sort(function (a, b) { return a.at - b.at; });
    blocks.forEach(function (it) { size += 5 + it.bytes.length; });
    out = new Uint8Array(size);
    function write(at, bytes) { out.set(bytes, at); }
    function four(n) { return [n >>> 24, n >> 16 & 255, n >> 8 & 255, n & 255]; }
    write(0, [0x1F, 0x43, 0xB6, 0x75, 1, 0, 0, 0]); write(8, four(size - 12)); write(12, [0xE7, 0x84]); write(14, four(from));
    blocks.forEach(function (it) {
      var length = it.bytes.length, time = it.at - from;
      write(i, [0xA3]); write(i + 1, four(length + 0x10000000)); write(i + 5, it.bytes); write(i + 6, [time >> 8, time & 255]);
      i += 5 + length;
    });
    return out;
  }
  // Keeps the player's surroundings filled, in whole seconds from p.first to p.next.
  function feedFile(b, p) {
    var tape = p.tape, film = tape || hush, here = Math.max(0, Math.floor(aim - 0.5)), end, to, isEmpty;
    if (!isWhole(hush) || !film.head) return false;
    if (!p.hasHead) { b.appendBuffer(film.bytes.subarray(0, film.head)); p.hasHead = true; return true; }
    end = !tape || isWhole(tape) ? 1e9 : Math.floor(Math.min(lastTime(tape.picture), lastTime(tape.sound)) / 1000);
    if (here < p.first || here > p.next) { // a jump to a place that the player has not got
      isEmpty = p.next <= p.first;
      p.first = p.next = here;
      if (!isEmpty) { b.remove(base, Infinity); return true; }
    }
    to = Math.min(end, here + fillAhead, p.next + 10);
    if (to <= p.next || to - p.next < 3 && to !== end && p.next >= here + 5) return false;
    b.appendBuffer(cut(tape, p.next * 1000, to * 1000));
    p.next = to;
    return true;
  }

  // ---- in step with the game --------------------------------------------------------------------------------------------------

  // Before a song and during a pause the player is parked: paused, at the place where it will be needed, so that it starts at the right moment.
  // After a jump of the game it is parked a little ahead. Small differences are made up by playing a few percent faster or slower, but not on a TV:
  // an LG needs up to 70 s for a change of the speed now and then, and this page stands still for as long.
  var errors = [], error = 0, heardAt = -1e9;
  var parked = null, parkedAt = 0, arrivedAt = 0, why = '', isResting = false; // the place (s); when it was sent there, and got there; what for; while the game stands still
  var startedAt = 0, slip = 0, hasLearned = false, timer = 0, stoppedAt = 0, stillSince = 0, movedAt = 0, lastAt = 0;
  var early = 0.25; // seconds from the start of the song until this page is told about it
  var readyFor = '', hasWaited = false; // at its start the game waits until this page says that it is ready
  // Ready means: in its place, and the pictures have come evenly for a while. While an LG still reads the song's file, its sound would begin 0.3 s too late.
  function isCalm(since, ms) { var t = now(); return t - lastFrame < 100 && t - since > 100 && t - stumbledAt > ms || t - since > 2500; }
  // The first start of a new player is the one that takes an LG so long, and what begins then begins 0.3 s too late. So it belongs to the silence with
  // which the page opens. Should a song come first, the player starts once in the silence before the song, also when the song is already being sung.
  var firstAt = 0, firstFrom = 0;
  function watchFirstStart() {
    if (hasPlayed || video.paused || video.readyState < 3) return;
    if (!firstAt) { firstAt = now(); firstFrom = video.currentTime; }
    else if (isCalm(firstAt, playing === 'song' ? 100 : 1000) && (video.currentTime > firstFrom + 0.1 || now() - firstAt > 2500)) hasPlayed = true;
  }
  var jumps = [[], []], ahead = isTv ? [0.7, 0.7] : [0.4, 0.3]; // how long the last jumps took, and how far a jump aims ahead: in a file that was just opened, and later
  var reloads = [], tries = 0; // tries: jumps in a row that came too late
  function isTooLate(late) { return late > (isTv && tries < 2 ? 0.04 : 0.12); } // a TV can't catch up, because its speed is left alone: what begins late stays late
  function isHeard() { return now() - heardAt < 2500; }
  function setVolume() { var v = song.volume === undefined ? 1 : song.volume; if (Math.abs(video.volume - v) > 0.004) video.volume = v; }
  function setRate(r) { if (!isTv && video.playbackRate !== r && (r === 1 || Math.abs(video.playbackRate - r) > 0.006)) video.playbackRate = r; }
  function goesOn() { return mode === 'sing' && !!song.clock && song.clock.runs; }
  function wanted() { // the place that the player should show now
    var s = song.sound, pos = goesOn() ? position(now()) : Math.max(song.clock ? song.clock.pos : 0, song.start || 0);
    return (s.lead + pos + s.shift + settings.delay) / 1000;
  }

  // In a browser on a computer the player's clock tells what is heard. A TV's clock does not: on an LG it drifts, and it jumps by 0.12 s while the sound
  // goes on undisturbed. But the sound itself is exact: it begins 0.29 s after play() (0.215 s when the player has played before: 0.207 to 0.222 in five starts) and then runs as evenly as
  // the laptop's (measured with a microphone, tools/tv-view/ear.py). So for a TV this page reckons with the start and the time since then.
  var EAR = 0.01, playLag = 0.03; // on a computer: seconds from the player's clock to the ear; from play() until the clock moves (learned)
  var hasPlayed = false, reckoned = 0, reckonedAt = 0, extraLag = 0, odd = 0, leads = []; // extraLag: for a TV that is much slower than the LG; odd: starts in a row that did not go as reckoned
  function lag() { return isTv ? (hasPlayed ? 0.215 : 0.29) + extraLag : playLag + EAR; } // seconds from play() to the ear
  function heard() { // the place that is heard now
    if (!isTv) return place() - EAR;
    var t = now();
    reckoned += (t - reckonedAt) / 1000 * video.playbackRate; reckonedAt = t;
    return reckoned;
  }
  function leap() { return ahead[hasPlayed ? 1 : 0]; }
  function park(to, what) {
    errors = []; leads = []; clearTimeout(timer); timer = 0;
    parked = aim = Math.max(0, to); parkedAt = now(); arrivedAt = 0; why = what; isResting = what === 'rest';
    tries = what === 'late' ? tries + 1 : 0;
    if (!isResting) count.jumps++;
    setRate(1);
    if (!video.paused) video.pause();
    video.currentTime = base + parked;
    feed();
  }
  function hasArrived() {
    if (arrivedAt) return true;
    if (parked === null) return false;
    if (!isLoaded(parked)) parkedAt = now(); // the time that the file needs is not the jump's
    if (video.seeking || video.readyState < 3 || Math.abs(place() - parked) > 0.3) return false;
    arrivedAt = now();
    var i = hasPlayed ? 1 : 0;
    jumps[i].push((arrivedAt - parkedAt) / 1000);
    if (jumps[i].length > 4) jumps[i].shift();
    ahead[i] = clamp(Math.max.apply(null, jumps[i]) * 1.2 + 0.1, isTv ? 0.4 : 0.15, 8);
    send({ t: 'jump', why: why, to: +parked.toFixed(2), took: Math.round(arrivedAt - parkedAt) });
    return true;
  }
  video.onseeked = video.oncanplay = function () { if (playing === 'song' && song && song.sound) followSong(); };
  function followSong() { // every 50 ms, and at once when there is something new
    var t = now(), spot = wanted() + lag(), runs = goesOn(), late, told, lead; // spot: where a player that is started now would have to be parked
    var waits = !runs && !!(song.clock ? song.clock.wait : song.waits), rest = waits ? wanted() - 0.1 : spot + early; // rest: where to park while the game stands still
    if ((waits || runs) && isTv && reel && !hasPlayed && t - sourceAt < 5000) {
      if (video.paused && video.readyState > 2) start();
      aim = !base ? 0 : runs ? spot + leap() : rest;
      feed();
      return;
    }
    if (video.readyState < 1 || runs && parked === null && !startedAt && !isLoaded(spot + leap())) { // the file is still on its way
      aim = Math.max(0, runs ? spot + leap() : rest);
      feed();
      if (video.readyState < 1 && t - sourceAt > 10000) reload('does not load');
      return;
    }
    if (!runs) {
      if (isHeard()) heardAt = t; // the laptop need not step in after a pause
      if (parked === null && !video.paused) { video.pause(); stoppedAt = t; } // silent at once
      late = rest - parked; // before a song a small change needs no new jump: go() chooses the moment
      if (parked === null ? waits || t - stoppedAt > 300 : !isResting || (waits ? late < -0.06 || late > 0.2 : Math.abs(late) > 0.03)) park(rest, 'rest');
      hasWaited = waits;
      if (hasArrived() && waits && isCalm(arrivedAt, 300) && song.clock && readyFor !== song.id + '/' + song.clock.n) {
        readyFor = song.id + '/' + song.clock.n;
        send({ t: 'ready', song: song.id, n: song.clock.n });
      }
      feed();
      return;
    }
    if (parked === null && (!startedAt || video.paused && (!video.ended || spot < place() - 1))) { park(spot + leap(), startedAt ? 'stopped' : 'opened'); return; }
    if (parked !== null) {
      late = spot - parked;
      if (isResting) { // so long ago the song has gone on
        isResting = false;
        if (!hasWaited) {
          told = late + early;
          early = clamp(told > early ? told + 0.05 : (early + told + 0.05) / 2, 0.1, 0.8);
        }
      }
      if (!hasArrived()) {
        if (t - parkedAt > (reel ? 4000 : 10000) && hasSound(parked)) reload('does not arrive');
      } else if (isTooLate(late)) park(spot + leap(), 'late');
      else if (late > -0.06 && !timer) timer = setTimeout(go, Math.max(0, -late * 1000));
      feed();
      return;
    }
    aim = place();
    feed();
    if (video.ended) return;
    setVolume();
    if (video.currentTime !== lastAt) { lastAt = video.currentTime; movedAt = t; }
    else if (t - movedAt > 2000) { reload('stands still'); return; }
    if (video.seeking || t - startedAt < 700) return; // the clock is not steady yet
    errors.push(wanted() - heard());
    if (errors.length > 9) errors.shift();
    if (errors.length < 5) return;
    error = median(errors);
    lead = place() - heard(); // how far the player's clock is ahead of the ear: 0.13 to 0.26 s on the LG
    if (!hasLearned) {
      hasLearned = true;
      if (!isTv) { if (Math.abs(error) < 0.5) playLag = clamp(playLag + (error - slip) * 0.7, 0, 1); }
      else if (lead > -0.05 && lead < 0.5) odd = 0;
      else {
        reckoned += lead - 0.2; errors = [];
        if (++odd > 1) extraLag = clamp(extraLag + 0.2 - lead, -0.25, 1.5);
      }
      send({ t: 'start', at: +place().toFixed(2), off: Math.round(error * 1000), slip: Math.round(slip * 1000), lag: Math.round(lag() * 1000), early: Math.round(early * 1000), clock: Math.round(lead * 1000) });
      if (!errors.length) return;
    }
    leads.push(lead);
    if (leads.length > 20) leads.shift();
    late = Math.max.apply(null, leads) - lead; // the clock has fallen behind within a second: the player stood still for a moment
    if (Math.abs(error) > (isTv ? 0.15 : 0.25) || late > 0.2) { park(spot + leap(), 'off by ' + Math.round(error * 1000) + ', stood still ' + Math.round(late * 1000)); return; }
    heardAt = t;
    late = Math.abs(error) > 0.06 ? 0.04 : 0.02;
    if (Math.abs(error) > 0.012) setRate(1 + clamp(Math.round(error * 200) / 200, -late, late));
    else if (Math.abs(error) < 0.004) setRate(1);
  }
  function go() {
    timer = 0;
    if (parked === null || playing !== 'song' || !song || !song.sound || !goesOn()) return;
    slip = wanted() + lag() - parked;
    if (isTooLate(slip)) { park(parked + slip + leap(), 'late'); return; }
    if (trace) send({ t: 'go', at: Math.round(now() + offset), parked: parked, wanted: +wanted().toFixed(4) });
    startedAt = movedAt = reckonedAt = now(); reckoned = parked - lag();
    parked = null; hasLearned = false; hasPlayed = true;
    setVolume();
    start();
  }
  var trace = /look/.test(location.search) ? [] : null; // the page was opened with "?look": it writes down the player's clock for tools/tv-view/ear.py
  if (trace) setInterval(function () {
    if (playing !== 'song' || !song || !goesOn() || video.paused) return;
    trace.push(Math.round(now() + offset) + ',' + Math.round(place() * 1000));
    if (trace.length >= 50) { send({ t: 'trace', l: trace.join(' ') }); trace = []; }
  }, 100);
  // Measuring: notes down when this page stood still, whether a thread of its own (a worker) stood still too, and what happened just before.
  var notes = [];
  function note(text) { if (trace) { notes.push(Math.round(now() + offset) + ' ' + text); if (notes.length > 80) notes.shift(); } }
  if (trace) (function () {
    var last = now(), beside = null, wants = 0;
    // Every call to the player, its buffer, the line and the canvas that takes longer than 0.15 s.
    [HTMLMediaElement, window.SourceBuffer, window.MediaSource, window.TimeRanges, WebSocket, CanvasRenderingContext2D, window.ImageBitmap].forEach(function (kind) {
      if (!kind) return;
      Object.getOwnPropertyNames(kind.prototype).forEach(function (name) {
        var d = Object.getOwnPropertyDescriptor(kind.prototype, name);
        function timed(f, what) {
          return function () {
            var t = performance.now(), answer = f.apply(this, arguments), took = performance.now() - t;
            if (took > 150) note('slow ' + what + ' ' + kind.name + '.' + name + ' ' + Math.round(took) + ' ms, asked ' + Math.round(t + offset) + (what === 'set' ? ' ' + arguments[0] : ''));
            return answer;
          };
        }
        if (name === 'constructor' || !d.configurable) return;
        if (typeof d.value === 'function') d.value = timed(d.value, 'call');
        else if (d.get) { d.get = timed(d.get, 'get'); if (d.set) d.set = timed(d.set, 'set'); }
        else return;
        Object.defineProperty(kind.prototype, name, d);
      });
    });
    ['visibilitychange', 'freeze', 'resume'].forEach(function (k) { document.addEventListener(k, function () { note(k + ' ' + document.visibilityState); }); });
    ['blur', 'focus', 'pagehide', 'pageshow', 'resize'].forEach(function (k) { addEventListener(k, function () { note(k); }); });
    ['pause', 'playing', 'waiting', 'stalled', 'suspend', 'emptied', 'ended'].forEach(function (k) { video.addEventListener(k, function () { note('player ' + k); }); });
    try {
      new PerformanceObserver(function (list) {
        list.getEntries().forEach(function (e) {
          if (e.duration > 400) note('long frame ' + Math.round(e.duration) + ' ms, begun ' + Math.round(e.startTime + offset) + ', drawing after ' + Math.round(e.renderStart ? e.renderStart - e.startTime : -1) + '/' + Math.round(e.styleAndLayoutStart ? e.styleAndLayoutStart - e.startTime : -1) + ' ' + (e.scripts || []).map(function (it) {
            return it.invoker + ' ' + it.sourceFunctionName + '@' + it.sourceCharPosition + ' ' + Math.round(it.duration) + ' pause ' + Math.round(it.pauseDuration);
          }).join('; '));
        });
      }).observe({ type: 'long-animation-frame' });
    } catch (e) { note('no long frames: ' + e.message); }
    try {
      beside = new Worker(URL.createObjectURL(new Blob(['var o=performance.timeOrigin,l=performance.now(),g=[],n=0;setInterval(function(){var t=performance.now();n++;if(t-l>800)g.push([o+l,Math.round(t-l)]);l=t},100);onmessage=function(){postMessage({n:n,g:g});g=[]}'])));
      beside.onmessage = function (e) {
        send({ t: 'stood', notes: notes.splice(0), beside: e.data.g.map(function (it) { return Math.round(it[0] - performance.timeOrigin + offset) + ' for ' + it[1]; }), ticks: e.data.n, heap: performance.memory ? Math.round(performance.memory.usedJSHeapSize / 1e6) + '/' + Math.round(performance.memory.totalJSHeapSize / 1e6) + '/' + Math.round(performance.memory.jsHeapSizeLimit / 1e6) : '' });
      };
    } catch (e) { note('no worker: ' + e.message); }
    setInterval(function () {
      var t = now();
      if (t - last > 800) { note('stood still for ' + Math.round(t - last)); wants = t; }
      last = t;
      if (wants && t - wants > 3000 && line && line.readyState === 1 && beside) { wants = 0; beside.postMessage(0); }
    }, 100);
    setInterval(function () { if (line && line.readyState === 1 && beside) beside.postMessage(0); }, 60000);
  })();
  function reload(reason) {
    var t = now();
    send({ t: 'error', text: 'player ' + reason + ' at ' + place().toFixed(2) + ', opened again: ' + source });
    reloads = reloads.filter(function (at) { return t - at < 30000; });
    reloads.push(t);
    if (reloads.length > 3) { hasMemory = false; reloads = []; } // perhaps this browser is better at fetching the file itself
    if (playing === 'live') { live.n = 0; askLive(); } // its beginning is gone
    reel = null; source = '';
    choose();
  }

  // ---- the game's sound in the menus ------------------------------------------------------------------------------------------

  // A stream that never ends. It is heard about a second late, on a TV three seconds, which does not matter there.
  var live = { n: 0 }, liveAskedAt = 0, liveAt = 0;
  function askLive() {
    if (now() - liveAskedAt < 3000) return;
    liveAskedAt = now();
    send({ t: 'live' });
  }
  function takeLive(data) {
    var view = new DataView(data), n = view.getUint32(4, true), i = view.getUint32(8, true);
    if (i === 0) { live = { n: n, expected: 0, queue: [] }; choose(); }
    if (n !== live.n) return;
    liveAt = now();
    if (i !== live.expected || live.queue.length > 600) { live.n = 0; askLive(); return; }
    live.expected++;
    live.queue.push(new Uint8Array(data, 12));
    if (reel && reel.part === live) feed();
  }
  function feedLive(b, p) {
    var size = 0, all;
    if (!p.queue.length) return false;
    p.queue.forEach(function (it) { size += it.length; });
    all = new Uint8Array(size);
    size = 0;
    p.queue.forEach(function (it) { all.set(it, size); size += it.length; });
    b.appendBuffer(all);
    p.queue = [];
    return true;
  }
  function behind() { // seconds that lie ready behind the place that is played
    var b = video.buffered, end = b.length ? b.end(b.length - 1) : 0;
    return end > base ? end - Math.max(video.currentTime, base) : 0;
  }
  var reserve = 1, livePulledAt = 0; // seconds kept ahead; more after the player has run dry
  video.onwaiting = function () {
    if (playing === 'song' && parked === null && !video.seeking && now() - startedAt > 700 && goesOn()) { // it has run dry
      send({ t: 'waiting', at: +place().toFixed(2) });
      park(wanted() + lag() + leap(), 'dry');
    }
    if (playing === 'live' && from === 'live' && !video.seeking && place() > 1) { count.liveGaps++; if (!isTv) reserve = Math.min(reserve + 0.5, 3); }
  };
  // With one second in reserve and small changes of place and speed, an LG's player got stuck every few minutes, and the page with it, for up to 85 s.
  // So a TV has three seconds in reserve, waits for them before it starts and when they have become too few, and the player is left alone otherwise.
  var low = isTv ? 1.6 : 0, isFilling = false;
  if (isTv) reserve = 3;
  function followLive() {
    var b = video.buffered, first = b.length ? b.start(b.length - 1) : 0, late = behind();
    if (!b.length || b.end(b.length - 1) <= base) return; // nothing has come yet
    if (video.currentTime < first) { video.currentTime = first + 0.01; return; }
    if (video.seeking) return;
    if (isFilling) {
      if (late < reserve) return;
      isFilling = false;
      start();
    } else if (late < low) {
      isFilling = true; count.liveGaps++;
      video.pause();
    } else if (late > reserve + (isTv ? 1.5 : 3) && now() - livePulledAt > 10000) { livePulledAt = now(); count.liveGaps++; video.currentTime = b.end(b.length - 1) - reserve; }
    else if (late > reserve + 0.6) setRate(1.04);
    else if (late < reserve) setRate(1);
  }

  // ---- the game's picture in the menus, and the music video --------------------------------------------------------------------

  var menu = $('menu').getContext('2d', { alpha: false }), film = $('film').getContext('2d', { alpha: false });
  function showPicture(data, isFilm) {
    function done() { send({ t: 'shown' }); }
    if (isFilm !== (mode === 'sing')) { done(); return; }
    var blob = new Blob([new Uint8Array(data, 16)], { type: 'image/jpeg' });
    function draw(image, width, height) {
      var g = isFilm ? film : menu;
      if (g.canvas.width !== width || g.canvas.height !== height) { g.canvas.width = width; g.canvas.height = height; }
      g.drawImage(image, 0, 0);
      if (!isFilm && mode !== 'sing') document.body.className = 'menu';
      if (isFilm && song && song.film && !song.filmShown) { song.filmShown = true; showStill(); }
      count.pictures++;
      done();
    }
    if (window.createImageBitmap) {
      createImageBitmap(blob).then(function (b) { draw(b, b.width, b.height); b.close(); }, done);
    } else {
      var image = new Image(), url = URL.createObjectURL(blob);
      image.onload = function () { draw(image, image.naturalWidth, image.naturalHeight); URL.revokeObjectURL(url); };
      image.onerror = done;
      image.src = url;
    }
  }
  function showStill() {
    var moves = !!(song && song.filmShown);
    $('film').style.display = moves ? 'block' : 'none';
    $('still').className = song && song.picture && !moves ? 'on' : '';
  }

  // ---- the song on the screen -------------------------------------------------------------------------------------------------

  var W = 0, H = 0, S = 1; // size of the page, and pixels of a canvas per pixel of the page
  function size(canvas, w, h) { canvas.width = Math.max(1, Math.round(w * S)); canvas.height = Math.max(1, Math.round(h * S)); }
  function element(name, parent, tag) { var e = document.createElement(tag || 'div'); e.className = name; parent.appendChild(e); return e; }
  function rounded(g, x, y, w, h, r) {
    r = Math.min(r, w / 2, h / 2);
    g.beginPath();
    g.moveTo(x + r, y); g.arcTo(x + w, y, x + w, y + h, r); g.arcTo(x + w, y + h, x, y + h, r); g.arcTo(x, y + h, x, y, r); g.arcTo(x, y, x + w, y, r);
    g.closePath();
  }
  function parts(color) { return color.match(/[\d.]+/g).map(Number); }
  function withAlpha(color, alpha) { var c = parts(color); return 'rgba(' + c[0] + ',' + c[1] + ',' + c[2] + ',' + alpha + ')'; }
  function bright(color) { // dark colours of singers must stay readable as text
    var c = parts(color), light = 0.3 * c[0] + 0.59 * c[1] + 0.11 * c[2], mix = clamp((150 - light) / 200, 0, 0.6);
    return 'rgb(' + [0, 1, 2].map(function (i) { return Math.round(c[i] + (255 - c[i]) * mix); }).join(',') + ')';
  }

  function begin(m) {
    song = m;
    song.showWords = m.words; // on the notes; "words" becomes the two lines below
    song.words = null;
    song.kind = {};
    m.kinds.forEach(function (name, i) { song.kind[name] = i; });
    m.voices.forEach(function (lines) { lines.forEach(function (l) { prepareLine(l); }); });
    $('name').textContent = m.title; $('artist').textContent = m.artist;
    $('title').className = 'on'; $('left').textContent = '';
    $('rows').className = m.scores ? '' : 'unscored'; // "No Scores" in the song list: the lines stay as a guide
    $('still').removeAttribute('src');
    song.titleUntil = 0;
    showStill();
    layout();
  }
  function prepareLine(l) {
    l.notes = l.n.map(function (n) { return { a: n[0], length: n[1], b: n[0] + n[1], midi: n[2], text: n[3], kind: n[4] }; });
    var sum = 0;
    l.notes.forEach(function (n) { sum += n.midi; });
    l.average = l.notes.length ? Math.floor(sum / l.notes.length) : 60;
  }
  function forget(pos) { // the game has jumped back
    var beat = (pos - song.gap) / song.beat;
    song.players.forEach(function (p) {
      for (var id in p.row.sung) if (p.row.sung[id].a >= beat) delete p.row.sung[id];
      p.row.stars = []; p.row.dirty = true;
    });
  }

  function layout() {
    W = innerWidth; H = innerHeight; S = Math.min(devicePixelRatio || 1, 1920 / W);
    if (!song) return;
    var two = song.voices.length > 1, wordsHeight = H * 0.175, bar = H * 0.012;
    var canvases = document.querySelectorAll('.words');
    song.words = [];
    for (var v = 0; v < 2; v++) {
      canvases[v].style.display = v < song.voices.length ? 'block' : 'none';
      if (v >= song.voices.length) continue;
      canvases[v].style.height = wordsHeight + 'px';
      canvases[v].style.top = (two && v === 0 ? H * 0.012 : H - bar - wordsHeight) + 'px';
      song.words.push(new Words(canvases[v], song.voices[v], v, W, wordsHeight));
    }
    var order = song.players.map(function (p, i) { return i; }).sort(function (a, b) { return song.players[a].voice - song.players[b].voice || a - b; });
    var n = order.length, top = two ? H * 0.012 + wordsHeight : H * 0.065, bottom = H - bar - wordsHeight - H * 0.008;
    var height = Math.min((bottom - top) / n, H * ([0, 0.44, 0.33, 0.25][n] || 0.25));
    var rows = $('rows');
    rows.textContent = '';
    order.forEach(function (index, place) {
      var p = song.players[index], old = p.row;
      p.row = new Row(p, song.voices[p.voice], rows, bottom - (n - place) * height, height);
      if (old) { p.row.sung = old.sung; p.row.shown = old.shown; }
    });
    drawProgress();
  }

  function Row(p, lines, parent, top, height) {
    this.p = p; this.lines = lines; this.h = height * 0.94; this.sung = {}; this.stars = []; this.index = -1; this.shown = 0; this.dirty = true;
    var e = this.e = element('row', parent), who = element('who', e), face = element('face', who), d = Math.min(this.h * 0.82, H * 0.15);
    e.style.top = top + 'px'; e.style.height = this.h + 'px';
    face.style.width = face.style.height = d + 'px';
    var color = p.color || 'rgba(255,255,255,0.4)';
    face.innerHTML = '<svg viewBox="0 0 100 100"><circle cx="50" cy="50" r="46.5" fill="none" stroke="rgba(0,0,0,.55)" stroke-width="7"/>' +
      '<circle class="ring" cx="50" cy="50" r="46.5" fill="none" stroke="' + bright(color) + '" stroke-width="7" stroke-dasharray="0 400"/></svg>';
    this.ring = face.querySelector('.ring');
    var pic = element('pic', face);
    pic.style.backgroundColor = color;
    if (p.face) pic.style.backgroundImage = 'url(' + p.face + ')';
    var label = element('label', who);
    this.name = element('name', label); this.name.textContent = p.name; this.name.style.fontSize = Math.min(H * 0.034, this.h * 0.24) + 'px';
    this.score = element('score', label); this.score.textContent = '0'; this.score.style.fontSize = Math.min(H * 0.046, this.h * 0.32) + 'px';
    var notes = element('notes', e);
    this.canvas = element('', notes, 'canvas');
    this.w = W * 0.796;
    size(this.canvas, this.w, this.h);
    this.g = this.canvas.getContext('2d');
    this.back = document.createElement('canvas');
    size(this.back, this.w, this.h);
    this.rating = element('rating', notes); this.rating.style.fontSize = Math.min(H * 0.036, this.h * 0.26) + 'px';
    var count = Math.min(song.lines, song.players.length > 3 ? 7 : 10);
    this.lineCount = count;
    this.rowCount = Math.max(12, count * 2 - 3);
  }
  Row.prototype.y = function (l, midi) { // middle of a note, in canvas pixels; notes outside the rows are moved by octaves
    var half = this.rowCount / 2;
    while (midi - l.average > half) midi -= 12;
    while (midi - l.average < -half) midi += 12;
    var i = clamp(Math.floor(half) + midi - l.average, 0, this.rowCount - 1), h = 1 / this.lineCount / 2;
    return (1 - (h + (1 - 2 * h) * i / this.rowCount)) * this.canvas.height;
  };
  Row.prototype.x = function (l, beat) { // a short line takes only a part of the width, in the middle like its words; song.full = beats of the whole width
    var length = Math.max(1, l.b - l.a), full = Math.max(length, song.full || 0);
    return (beat - l.a + (full - length) / 2) / full * (this.canvas.width - 8 * S) + 4 * S;
  };
  Row.prototype.sing = function (m) {
    var s = this.sung[m.i];
    if (!s) s = this.sung[m.i] = { l: m.l, a: m.a, shown: m.a };
    s.b = m.b; s.m = m.m; s.n = m.n;
    this.dirty = true;
  };
  Row.prototype.star = function (m) { this.stars.push({ l: m.l, n: m.n, at: now() }); this.dirty = true; };
  Row.prototype.rate = function (m) {
    var r = this.rating;
    r.textContent = m.text; r.style.backgroundColor = withAlpha(m.color, 0.8);
    r.className = 'rating'; void r.offsetWidth; r.className = 'rating on' + (m.perfect ? ' perfect' : '');
  };
  Row.prototype.drawBack = function () {
    var g = this.back.getContext('2d'), w = this.back.width, height = this.back.height, l = this.lines[this.index], self = this;
    g.clearRect(0, 0, w, height);
    if (!l) return;
    g.fillStyle = 'rgba(220,220,235,.28)';
    var h = 1 / this.lineCount / 2;
    for (var i = 0; i < this.rowCount; i += 2) g.fillRect(0, Math.round((1 - (h + (1 - 2 * h) * i / this.rowCount)) * height), w, Math.max(1, Math.round(S)));
    var half = height * h, color = this.p.color || 'rgba(255,255,255,0.35)';
    l.notes.forEach(function (n) {
      if (n.kind === song.kind.Freestyle || n.length <= 0) return;
      var golden = n.kind === song.kind.Golden || n.kind === song.kind.RapGolden, c = golden ? song.golden : color;
      var x = self.x(l, n.a), y = self.y(l, n.midi), width = self.x(l, n.b) - x;
      rounded(g, x + S, y - half + S, Math.max(2 * S, width - 2 * S), 2 * half - 2 * S, 12 * S);
      g.fillStyle = 'rgba(0,0,0,.45)'; g.fill();
      g.fillStyle = withAlpha(c, golden ? 0.5 : 0.38); g.fill();
      g.lineWidth = 2 * S; g.strokeStyle = golden ? c : bright(c); g.stroke();
      if (song.showWords) {
        g.font = (golden ? 'bold ' : n.kind === song.kind.Rap ? 'bold italic ' : '') + Math.round(half * 1.25) + 'px ' + font;
        g.fillStyle = '#fff'; g.textAlign = 'center'; g.textBaseline = 'middle';
        g.fillText(n.text.replace(/_/g, ' ').trim(), x + width / 2, y);
      }
    });
  };
  Row.prototype.draw = function (index, beat, ms) {
    if (index !== this.index) { this.index = index; this.drawBack(); this.dirty = true; }
    if (!this.dirty) return;
    this.dirty = false;
    var g = this.g, l = this.lines[index], id, s;
    g.clearRect(0, 0, this.canvas.width, this.canvas.height);
    if (!l) return;
    g.drawImage(this.back, 0, 0);
    var half = this.canvas.height / this.lineCount / 2, inset = 3 * S, bars = [], last;
    for (id in this.sung) {
      s = this.sung[id];
      if (s.l !== index) continue;
      if (s.shown < s.b) { s.shown = Math.min(s.b, Math.max(s.shown, s.b - 3) + ms / song.beat * 1.15); this.dirty = true; }
      // A gap of less than a tenth of a second on the same tone in the same note is a consonant or a crack in the voice: one bar goes on.
      if (last && s.n >= 0 && s.n === last.n && s.m === last.m && (s.a - last.b) * song.beat < 100) { last.b = s.b; last.shown = s.shown; }
      else bars.push(last = { a: s.a, b: s.b, shown: s.shown, m: s.m, n: s.n });
    }
    for (var k = 0; k < bars.length; k++) {
      s = bars[k];
      var x = this.x(l, Math.max(l.a, s.a)), width = this.x(l, Math.min(l.b, s.shown)) - x, y = this.y(l, s.m); // the line ends with its last note
      if (width <= 2 * inset) continue;
      rounded(g, x + inset, y - half + inset, width - 2 * inset, 2 * half - 2 * inset, 8 * S);
      g.fillStyle = s.n < 0 ? 'rgba(160,160,160,.3)' : this.p.bar; g.fill();
    }
    for (var i = this.stars.length - 1; i >= 0; i--) {
      s = this.stars[i];
      var age = (now() - s.at) / 900, n = s.l === index ? l.notes[s.n] : null;
      if (age > 1 || !n) { this.stars.splice(i, 1); this.dirty = true; continue; }
      star(g, this.x(l, n.b) - 4 * S, this.y(l, n.midi) - half, half * (0.7 + 1.1 * Math.sin(Math.PI * Math.min(1, age * 1.15))), age * 2, clamp(2.2 - 2.2 * age, 0, 1));
      this.dirty = true;
    }
  };
  function star(g, x, y, r, turn, alpha) {
    g.save();
    g.translate(clamp(x, r, 1e5), Math.max(y, r)); g.rotate(turn); g.globalAlpha = alpha;
    g.beginPath();
    for (var i = 0; i < 10; i++) { var a = Math.PI * i / 5, d = i % 2 ? r * 0.42 : r; g.lineTo(Math.sin(a) * d, -Math.cos(a) * d); }
    g.closePath();
    g.fillStyle = '#ffe14d'; g.fill(); g.lineWidth = S; g.strokeStyle = '#fff6c8'; g.stroke();
    g.restore();
  }
  Row.prototype.count = function (ms, best) {
    var score = this.p.score || 0;
    if (this.shown !== score) {
      var step = Math.max(1, Math.abs(score - this.shown) * Math.min(1, ms / 260));
      this.shown = this.shown < score ? Math.min(score, this.shown + step) : score;
      this.score.textContent = Math.round(this.shown);
      this.ring.setAttribute('stroke-dasharray', (this.shown / 10000 * 292.2) + ' 400');
    }
    var leads = best > 0 && score === best && song.players.length > 1;
    if (leads !== this.leads) { this.leads = leads; this.e.className = leads ? 'row leads' : 'row'; }
  };

  // Two lines of words: the current one, over which the colour runs, and the next one.
  var font = 'Roboto, "LG Smart UI", "Noto Sans", "Open Sans", Arial, sans-serif';
  function hasKanji() { // can this TV show Japanese titles? Without such letters all signs look like the same empty box
    var c = document.createElement('canvas'), g = c.getContext('2d'); c.width = c.height = 32; g.font = '24px ' + font;
    function look(sign) { g.clearRect(0, 0, 32, 32); g.fillText(sign, 2, 26); return c.toDataURL(); }
    return look('\u590f') !== look('\u796d');
  }
  function Words(canvas, lines, voice, w, h) {
    this.canvas = canvas; this.lines = lines; this.index = -1; this.drawn = null;
    size(canvas, w, h);
    this.g = canvas.getContext('2d');
    this.split = Math.round(canvas.height * 0.58);
    this.plain = document.createElement('canvas'); this.plain.width = canvas.width; this.plain.height = this.split;
    this.colored = document.createElement('canvas'); this.colored.width = canvas.width; this.colored.height = this.split;
    var first = song.players.filter(function (p) { return p.voice === voice && p.color; })[0];
    this.color = first ? bright(first.color) : '#f2793d';
  }
  // Draws a line of words and returns where each note's text begins and ends.
  Words.prototype.write = function (g, l, middle, size, colors) {
    var pieces = l.notes.map(function (n) { return n.text.replace(/_/g, ' '); });
    if (pieces.length) { pieces[0] = pieces[0].replace(/^\s+/, ''); pieces[pieces.length - 1] = pieces[pieces.length - 1].replace(/\s+$/, ''); }
    var slanted = l.notes.map(function (n) { return n.kind !== song.kind.Normal && n.kind !== song.kind.Golden; });
    var all = slanted.every(Boolean) && slanted.length > 0, mixed = !all && slanted.some(Boolean), x, spans;
    function setFont(i) { g.font = (all || (mixed && slanted[i]) ? 'italic ' : '') + '600 ' + size + 'px ' + font; }
    while (true) {
      x = 0; spans = [];
      var text = '';
      for (var i = 0; i < pieces.length; i++) {
        setFont(i);
        var from = x;
        if (mixed) x += g.measureText(pieces[i]).width;
        else { text += pieces[i]; x = g.measureText(text).width; } // measured together, so letters keep their usual distance
        spans.push([from, x]);
      }
      if (x <= this.canvas.width * 0.95 || size < 8) break;
      size = Math.floor(size * Math.min(0.97, this.canvas.width * 0.95 / x));
    }
    var left = (this.canvas.width - x) / 2;
    g.textAlign = 'left'; g.textBaseline = 'middle'; g.lineJoin = 'round';
    colors.forEach(function (c) {
      c.g.textAlign = 'left'; c.g.textBaseline = 'middle'; c.g.lineJoin = 'round';
      function put(i, piece, at) {
        setFont(i); c.g.font = g.font;
        c.g.lineWidth = size * 0.17; c.g.strokeStyle = 'rgba(0,0,0,.82)'; c.g.strokeText(piece, at, middle);
        c.g.fillStyle = c.color; c.g.fillText(piece, at, middle);
      }
      if (mixed) pieces.forEach(function (piece, i) { put(i, piece, left + spans[i][0]); });
      else put(0, pieces.join(''), left);
    });
    return spans.map(function (s, i) {
      // the colour does not run through the spaces between words
      setFont(i);
      var before = pieces[i].length - pieces[i].replace(/^\s+/, '').length, after = pieces[i].length - pieces[i].replace(/\s+$/, '').length, space = g.measureText(' ').width;
      return [left + s[0] + before * space, Math.max(left + s[0] + before * space, left + s[1] - (after < pieces[i].length ? after : 0) * space)];
    });
  };
  Words.prototype.draw = function (index, beat) {
    var g = this.g, w = this.canvas.width, h = this.canvas.height, l = this.lines[index];
    if (index !== this.index) {
      this.index = index;
      this.drawn = null;
      var a = this.plain.getContext('2d'), b = this.colored.getContext('2d'), next = this.lines[index + 1];
      a.clearRect(0, 0, w, h); b.clearRect(0, 0, w, h); g.clearRect(0, 0, w, h);
      this.spans = l ? this.write(a, l, this.split / 2, Math.round(h * 0.4), [{ g: a, color: '#f4f2f8' }, { g: b, color: this.color }]) : [];
      if (next) { g.globalAlpha = 0.72; this.write(g, next, this.split + (h - this.split) * 0.45, Math.round(h * 0.27), [{ g: g, color: '#cfc9e0' }]); g.globalAlpha = 1; }
      this.from = index > 0 ? this.lines[index - 1].e : -1e9;
    }
    var x = 0, marker = -1;
    if (l && l.notes.length) {
      var first = l.notes[0];
      if (beat < first.a) {
        var from = Math.max(this.from, first.a - 4000 / song.beat);
        if ((first.a - from) * song.beat >= 500 && beat > from) marker = (beat - from) / (first.a - from) * this.spans[0][0];
      }
      for (var i = 0; i < l.notes.length && beat >= l.notes[i].a; i++) {
        var n = l.notes[i], s = this.spans[i];
        x = s[0] + (s[1] - s[0]) * clamp((beat - n.a) / Math.max(0.01, n.length), 0, 1);
      }
    }
    var state = Math.round(x) + '/' + Math.round(marker);
    if (state === this.drawn) return;
    this.drawn = state;
    g.clearRect(0, 0, w, this.split);
    g.drawImage(this.plain, 0, 0);
    x = Math.round(x);
    if (x > 0) g.drawImage(this.colored, 0, 0, x, this.split, 0, 0, x, this.split);
    if (marker >= 0) {
      var r = h * 0.075, y = this.split / 2, at = Math.max(0, marker - r * 1.6);
      g.beginPath(); g.moveTo(at, y - r); g.lineTo(at + r * 1.5, y); g.lineTo(at, y + r); g.closePath();
      g.fillStyle = this.color; g.fill(); g.lineWidth = 2 * S; g.strokeStyle = 'rgba(0,0,0,.6)'; g.stroke();
    }
  };

  function drawProgress() {
    if (!song || !song.sound || !song.sound.end) return;
    var canvas = $('progress').querySelector('canvas'), h = H * 0.009;
    size(canvas, W, h);
    var g = canvas.getContext('2d'), n = song.voices.length, start = song.start, length = song.sound.end - start;
    song.voices.forEach(function (lines, v) {
      var singer = song.players.filter(function (p) { return p.voice === v && p.color; })[0];
      g.fillStyle = singer ? withAlpha(bright(singer.color), 0.85) : 'rgba(255,255,255,.6)';
      lines.forEach(function (l) {
        var a = (song.gap + l.a * song.beat - start) / length, b = (song.gap + l.b * song.beat - start) / length;
        g.fillRect(a * canvas.width, v * canvas.height / n, Math.max(1, (b - a) * canvas.width), canvas.height / n);
      });
    });
  }

  // The line whose time it is. A row waits a little longer, because what was sung at the end of a line arrives with the microphone's delay.
  function lineAt(lines, beat, from) {
    var i = from > 0 && from < lines.length && lines[from - 1].k <= beat ? from : 0;
    while (i < lines.length && lines[i].k <= beat) i++;
    return i;
  }

  // What is drawn now is on the screen about two pictures later, so lines and words are drawn for that moment.
  var lastFrame = 0, stumbledAt = 0, lastSlow = 0, intervals = [], interval = 16.7;
  function frame(t) {
    requestAnimationFrame(frame);
    if (t - lastFrame > 100) stumbledAt = t;
    var ms = clamp(t - lastFrame, 0, 100);
    lastFrame = t;
    count.frames++;
    intervals.push(ms);
    if (intervals.length > 40) { interval = median(intervals); intervals = []; }
    if (document.body.className !== 'sing' || !song || !song.words) return;
    var pos = song.clock ? position(t + 2 * interval + 10 + settings.words) : -1e9, beat = (pos - song.gap) / song.beat;
    song.words.forEach(function (w) { w.draw(lineAt(w.lines, beat, w.index), beat); });
    var best = Math.max.apply(null, song.players.map(function (p) { return p.score || 0; }));
    song.players.forEach(function (p) {
      var row = p.row, index = lineAt(row.lines, beat, row.index);
      if (index !== row.index && row.index >= 0) {
        var next = row.lines[index], wait = Math.min(p.delay + 60, 400) / song.beat;
        if (index === row.index + 1 && beat < row.lines[row.index].k + wait && (!next || beat < next.a)) index = row.index;
      }
      row.draw(index, beat, ms);
      row.count(ms, best);
    });
    if (t - lastSlow > 200) {
      lastSlow = t;
      if (song.clock && song.clock.runs && !song.titleUntil) song.titleUntil = t + 5000;
      if (song.titleUntil && t > song.titleUntil) $('title').className = '';
      if (song.sound && song.sound.end && song.clock) {
        var left = Math.max(0, Math.round((song.sound.end - pos) / 1000));
        $('left').textContent = Math.floor(left / 60) + ':' + ('0' + left % 60).slice(-2);
        $('done').style.transform = 'scaleX(' + clamp((pos - song.start) / (song.sound.end - song.start), 0, 1) + ')';
      }
    }
  }

  // ---- the rehearsal ----------------------------------------------------------------------------------------------------------

  // What a TV draws for the first time takes it long: at the first song an LG's picture stood still for more than a second, at the first skip for almost
  // one more, and the player waited for it. So the page draws a line of a song while it opens, with everything that can happen in one, too faint to be seen.
  function rehearse(then) {
    var kinds = ['Normal', 'Golden', 'Freestyle', 'Rap', 'RapGolden'], color = 'rgb(242,121,61)', step = 0, row, isOver = false;
    function line(a) { return { a: a, b: a + 40, e: a + 44, k: a + 44, n: kinds.map(function (kind, i) { return [a + 8 * i, 7, 60 + i, 'Abcdefg ', i]; }) }; }
    begin({
      title: 'Abcdefg', artist: 'Abcdefg', gap: 0, beat: 100, start: 0, golden: 'rgb(255,215,0)', lines: 10, words: true, scores: true, kinds: kinds, voices: [[line(0), line(44)]],
      players: [{ name: 'Abcdefg', voice: 0, color: color, bar: color, delay: 0, face: null, score: 5000 }], sound: { end: 9000 }
    });
    row = song.players[0].row;
    row.sing({ i: 0, l: 0, a: 0, b: 7, m: 60, n: 0 }); row.sing({ i: 1, l: 0, a: 8, b: 15, m: 63, n: -1 });
    row.star({ l: 0, n: 1 }); row.rate({ text: 'Abcdefg', color: color, perfect: true });
    $('left').textContent = '1:23'; $('done').style.transform = 'scaleX(0.5)'; $('film').style.display = 'block';
    document.body.className = 'sing faint';
    function end() {
      if (isOver) return;
      isOver = true; song = null;
      document.body.className = $('title').className = $('rows').textContent = $('left').textContent = '';
      showStill();
      then();
    }
    (function next() {
      if (isOver) return;
      if (step > 15) { end(); return; }
      var beat = step * 3 - 6; // first the arrow before the words, then the colour runs over them
      song.words[0].draw(0, beat);
      row.draw(0, beat, 33); row.count(33, 5000);
      step++;
      requestAnimationFrame(next);
    })();
    setTimeout(end, 4000); // a page that nobody sees gets no pictures to draw
  }

  // ---- keys and clocks --------------------------------------------------------------------------------------------------------

  function touched() {
    if (blocked) { blocked = false; hint('sound', ''); choose(); }
    var e = document.documentElement;
    if (!document.fullscreenElement && e.requestFullscreen) { var p = e.requestFullscreen(); if (p && p.catch) p.catch(function () {}); }
  }
  addEventListener('click', touched);
  addEventListener('keydown', function (e) {
    var sound = e.keyCode === 39 ? 10 : e.keyCode === 37 ? -10 : 0, words = e.keyCode === 38 ? 10 : e.keyCode === 40 ? -10 : 0;
    if (!sound && !words || blocked) { touched(); return; }
    e.preventDefault();
    if (sound && settings.from === 'laptop') hint('delay', 'The sound comes from the laptop', 2500);
    else if (sound) {
      settings.delay = clamp(settings.delay + sound, -500, 1000);
      send({ t: 'delay', v: settings.delay });
      hint('delay', 'Sound ' + Math.abs(settings.delay) + ' ms ' + (settings.delay < 0 ? 'later' : 'earlier') + '   (\u25B6 earlier, \u25C0 later)', 2500);
    } else {
      settings.words = clamp(settings.words + words, -500, 500);
      send({ t: 'words', v: settings.words });
      hint('delay', 'Lines and words ' + Math.abs(settings.words) + ' ms ' + (settings.words < 0 ? 'later' : 'earlier') + '   (\u25B2 earlier, \u25BC later)', 2500);
    }
  });
  addEventListener('resize', layout);

  setInterval(function () {
    watchFirstStart();
    if (playing === 'song' && song && song.sound) followSong();
    else if (playing === 'live') followLive();
    else if (playing === 'awake' && reel) { aim = Math.max(0, place()); feed(); }
    tell();
  }, 50);
  setInterval(function () {
    ping();
    if (!song || !song.clock || song.clock.runs) stillSince = 0; else if (!stillSince) stillSince = now();
    if ((playing === 'song' ? !song || isLongPause() : playing === (from === 'song' ? 'awake' : '') || playing !== 'awake' && from === 'song' || video.paused) && !video.error && !isAlone) choose();
    if (from === 'live' && allowed && settings.from !== 'laptop' && line && now() - liveAt > 3000) askLive();
    if (line && now() - lastHeard > 5000) { isSilent = true; line.onclose = null; line.close(); lost(); }
    if (lostAt && now() - lostAt > (isSilent && playing === 'song' && goesOn() ? 90000 : 3000) && !hints.game) { // a song needs no line for a while
      hint('game', 'Waiting for the game ...');
      waitsSince = now();
      song = null; mode = 'menu'; from = 'live'; live = { n: 0 }; document.body.className = '';
      showStill(); choose();
    }
    // A game that ends closes this page on a TV with Google Cast. One that crashes can't, so after a minute the page goes by itself. In a browser
    // that does not allow that, it at least keeps the TV awake no longer.
    if (waitsSince && now() - waitsSince > 60000 && !isAlone) { isAlone = true; video.pause(); window.close(); }
  }, 1000);
  setInterval(function () {
    send({
      t: 'stats', mode: mode, fps: Math.round(count.frames / 5), frame: +interval.toFixed(1), rtt: +rtt.toFixed(1), pictures: count.pictures,
      plays: playing + (blocked ? ' blocked' : video.muted ? ' muted' : ''), at: +place().toFixed(2), base: base, ready: video.readyState, rate: video.playbackRate,
      song: playing === 'song' ? { error: +(error * 1000).toFixed(1), lag: Math.round(lag() * 1000), early: Math.round(early * 1000), ahead: +leap().toFixed(1), clock: Math.round((place() - heard()) * 1000), parked: parked !== null, jumps: count.jumps, stock: +behind().toFixed(1), loaded: reel && reel.part.tape ? +(reel.part.tape.size / 1e6).toFixed(1) : -1 } : undefined,
      live: playing === 'live' ? { behind: +behind().toFixed(2), gaps: count.liveGaps } : undefined
    });
    count.frames = 0; count.pictures = 0;
  }, 5000);
  addEventListener('error', function (e) { send({ t: 'error', text: e.message + ' at ' + e.filename + ':' + e.lineno }); });
  choose();
  if (isTv) rehearse(connect); else connect();
  requestAnimationFrame(frame);

  window.tvView = {
    get song() { return song; }, get mode() { return mode; }, get offset() { return offset; }, get error() { return error; }, get playing() { return playing; },
    get interval() { return interval; }, get parked() { return parked; }, get ahead() { return leap(); }, get early() { return early; }, isHeard: isHeard, position: position, count: count, video: video, place: place,
    get reel() { return reel; }, get base() { return base; }, get hasPlayed() { return hasPlayed; }, reload: reload
  };
})();
