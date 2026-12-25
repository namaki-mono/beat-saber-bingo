// The caster overlay: watches one room over /watch and draws it. It only ever sends the room's code and key.
// Names and titles come from other people, so they are only ever set as text, never as markup.

const PROTOCOL_VERSION = 4;   // must match ProtocolCodec.Version (a test checks)
const STAGE = { width: 1920, height: 1080 };
const HEADER = 34;            // a window's header sits above it, so windows stay this far from the top
const CONTROLS_MS = 3000;
const FEED_LENGTH = 60;

const TEAMS = [
  { name: 'Red', color: '#ff5a5a' },
  { name: 'Blue', color: '#4fa3ff' },
  { name: 'Green', color: '#4fd17a' },
  { name: 'Yellow', color: '#ffd23f' },
];
const DIFFICULTIES = { expertPlus: 'Expert+' };
const MODIFIERS = {
  fasterSong: ['FS', 'Faster Song'],
  superFastSong: ['SF', 'Super Fast Song'],
  slowerSong: ['SS', 'Slower Song'],
  ghostNotes: ['GN', 'Ghost Notes'],
  disappearingArrows: ['DA', 'Disappearing Arrows'],
  smallNotes: ['SN', 'Small Notes'],
  proMode: ['PM', 'Pro Mode'],
};
const MODS = { noodleExtensions: 'Noodle', mappingExtensions: 'Mapping Ext.', vivify: 'Vivify' };
const VERBS = { claimed: 'claimed', stolen: 'stole', raised: 'raised' };
const DEFAULT_LAYOUT = {
  status: { x: 750, y: 40 },
  board: { x: null, y: 214 },   // centered: its width depends on the board
  mini: { x: 1521, y: 394, hidden: true },   // between the tile and the events
  teams: { x: 24, y: 40 },
  totals: { x: 24, y: 590 },
  details: { x: 1356, y: 40 },
  events: { x: 1356, y: 640 },
};
/** The smallest a window gets. The tile window always keeps its map and one score, whatever its text size. */
const minSize = id => (id === 'details' ? { width: 330 * (layout.details?.zoom ?? 1), height: 250 * (layout.details?.zoom ?? 1) } : { width: 200, height: 60 });
/** Windows that only scale, so they keep their shape, and how small they get. */
const SCALED = { board: 0.3, mini: 0.5 };
const CLOCK = { width: 420, height: 136 };   // its size at normal text size

const $ = id => document.getElementById(id);
const moving = matchMedia('(prefers-reduced-motion: no-preference)');

// ---- Small helpers ----

/** An element with a class and children; strings become text. */
function el(tag, className, ...children) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  node.append(...children.filter(c => c != null));
  return node;
}

function colored(text, color) {
  const node = el('span', '', text);
  if (color) node.style.color = color;
  return node;
}

const has = value => value !== undefined && value !== null;
const teamColor = team => (has(team) ? TEAMS[team]?.color : null) ?? '#f2f6fa';
const teamName = team => TEAMS[team]?.name ?? `Team ${team + 1}`;
const capital = text => text.charAt(0).toUpperCase() + text.slice(1);

/** Cut off, not rounded, like in the game: a lower score never reads as high as the one it lost to. */
function percent(score, max, decimals = 2) {
  if (!max) return score.toLocaleString('en-US');
  const scale = 10 ** decimals;
  return (Math.floor((score * 100 * scale) / max) / scale).toFixed(decimals) + '%';
}

function shortScore(score, max) {
  if (max) return percent(score, max, 1);
  return score >= 10000 ? `${Math.floor(score / 1000)}k` : String(score);
}

function duration(ms) {
  const s = Math.max(0, Math.ceil(ms / 1000));
  const two = n => String(n).padStart(2, '0');
  const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60;
  return h ? `${h}:${two(m)}:${two(s % 60)}` : `${m}:${two(s % 60)}`;
}

/** Saved between visits. Storage can be off, and then nothing is remembered. */
const saved = {
  read(key, fallback) {
    try { return JSON.parse(localStorage.getItem(`bingo.${key}`)) ?? fallback; } catch { return fallback; }
  },
  write(key, value) {
    try { localStorage.setItem(`bingo.${key}`, JSON.stringify(value)); } catch { /* not remembered */ }
  },
};

// ---- State ----

let target = null;        // { code, key }
let room = null;
let connection = '';      // what is wrong with it, for the clock window
let selected = null;      // the tile in the details window
let names = new Map();    // player id -> name, also for players who left
let feed = [];

/** Whether the fog of war leaves things out of what this page gets. */
const fogged = () => room?.phase === 'running' && room.settings.fogOfWar !== false && !target?.key;

const songName = tile => tile.songName || 'Unknown map';
const coverUrl = tile => `https://cfcdn.beatsaver.com/${encodeURIComponent(tile.mapHash.toLowerCase())}.jpg`;

/** A tile's scores, best first. The holder leads, and is there even when the fog hides their team's scores. */
function scoreRows(tile) {
  const held = has(tile.team);
  const rows = (tile.scores ?? [])
    .filter(s => !held || s.playerId !== tile.topPlayerId)
    .sort((a, b) => b.score - a.score);
  if (held) rows.unshift({ playerId: tile.topPlayerId, name: tile.topPlayerName, team: tile.team, score: tile.topScore, holder: true });
  return rows;
}

// ---- Windows ----

const layout = saved.read('layout', {});
const windows = [...document.querySelectorAll('.window')];
let scale = 1;

const place = id => ({ ...DEFAULT_LAYOUT[id], ...layout[id] });

function moveTo(win, x, y) {
  x ??= (STAGE.width - win.offsetWidth) / 2;
  win.style.left = `${Math.max(0, Math.min(x, STAGE.width - win.offsetWidth))}px`;
  win.style.top = `${Math.max(HEADER, Math.min(y, STAGE.height - win.offsetHeight))}px`;
}

function savePlace(win, changes) {
  layout[win.id] = { ...layout[win.id], ...changes };
  saved.write('layout', layout);
}

/** The boards only scale. The clock's text fills its window; the others have a text size of their own. */
function resize(win) {
  const { k, w, h, zoom } = place(win.id);
  if (SCALED[win.id]) {
    win.style.fontSize = `${10 * (k ?? 1)}px`;
    const most = Math.min(STAGE.width / win.offsetWidth, (STAGE.height - HEADER) / win.offsetHeight);
    if (most < 1) win.style.fontSize = `${10 * (k ?? 1) * most}px`;
    return;
  }
  const least = minSize(win.id);
  win.style.width = has(w) ? `${Math.max(w, least.width)}px` : '';
  win.style.height = has(h) ? `${Math.max(h, least.height)}px` : '';
  win.classList.toggle('sized', has(h));
  const text = win.id === 'status' ? Math.min((w ?? CLOCK.width) / CLOCK.width, has(h) ? h / CLOCK.height : Infinity) : zoom ?? 1;
  win.style.setProperty('--zoom', text);
}

/** Puts every window where it belongs. Their sizes follow the game, so this runs after every change. */
function arrange() {
  for (const win of windows) {
    const { x, y, z, hidden } = place(win.id);
    win.style.zIndex = z ?? 0;
    win.hidden = !room || !!hidden || (win.id === 'details' && selected === null) || (win.id === 'mini' && !room.board);
    if (win.hidden || win.querySelector('.dragging')) { /* leave it alone */ }
    else {
      resize(win);
      moveTo(win, x, y);
    }
    $(`show-${win.id}`).checked = !hidden;
  }
}

function setHidden(win, hidden) {
  savePlace(win, { hidden });
  if (!hidden) bringToFront(win);
  render();
}

function setUpWindow(win) {
  const title = win.dataset.title;
  win.append($('header').content.cloneNode(true));
  const handle = win.querySelector('.handle');
  handle.textContent = title;
  handle.setAttribute('aria-label', `Move ${title}. Use the arrow keys, with Shift to resize.`);
  setUpTextSize(win, title);
  setUpGrips(win);
  win.querySelector('.close').setAttribute('aria-label', `Hide ${title}`);
  win.querySelector('.close').addEventListener('click', () => {
    if (win.id === 'details') select(null);   // it comes back with the next tile
    else setHidden(win, true);
  });

  let grabX = 0, grabY = 0;
  handle.addEventListener('pointerdown', event => {
    if (event.button !== 0) return;
    const rect = win.getBoundingClientRect();
    grabX = event.clientX - rect.left;
    grabY = event.clientY - rect.top;
    handle.setPointerCapture(event.pointerId);
    handle.classList.add('dragging');
    bringToFront(win);
  });
  const follow = event => {
    if (!handle.hasPointerCapture(event.pointerId)) return;
    const stage = $('stage').getBoundingClientRect();
    moveTo(win, (event.clientX - grabX - stage.left) / scale, (event.clientY - grabY - stage.top) / scale);
  };
  handle.addEventListener('pointermove', follow);
  handle.addEventListener('pointerup', follow);   // a quick drag can end past its last move
  handle.addEventListener('lostpointercapture', () => {
    handle.classList.remove('dragging');
    savePlace(win, { x: win.offsetLeft, y: win.offsetTop });
  });
  handle.addEventListener('keydown', event => {
    const [dx, dy, way] = { ArrowLeft: [-1, 0, 'left'], ArrowRight: [1, 0, 'right'], ArrowUp: [0, -1, 'up'], ArrowDown: [0, 1, 'down'] }[event.key] ?? [];
    if (!way) return;
    event.preventDefault();
    if (event.shiftKey) {
      stretch(win, box(win), dx < 0 || dx > 0 ? 'e' : 's', dx * 15, dy * 15);
      $('moved').textContent = `${title} resized`;
      return;
    }
    moveTo(win, win.offsetLeft + dx * 15, win.offsetTop + dy * 15);
    savePlace(win, { x: win.offsetLeft, y: win.offsetTop });
    $('moved').textContent = `${title} moved ${way}`;
  });

  const shown = el('input');
  shown.type = 'checkbox';
  shown.id = `show-${win.id}`;
  shown.addEventListener('change', () => setHidden(win, !shown.checked));
  $('toggles').append(el('label', '', shown, title));
}

/** The window last touched goes in front, below the menu. */
function bringToFront(win) {
  const front = Math.max(0, ...windows.map(w => layout[w.id]?.z ?? 0));
  if (!front || layout[win.id]?.z !== front) savePlace(win, { z: Math.min(front + 1, 9999) });
  win.style.zIndex = layout[win.id].z;
}

function setUpTextSize(win, title) {
  const buttons = [win.querySelector('.smaller'), win.querySelector('.larger')];
  buttons.forEach((button, i) => {
    button.setAttribute('aria-label', `${i ? 'Larger' : 'Smaller'} text in ${title}`);
    // The boards and the clock grow with their window instead
    button.hidden = !!SCALED[win.id] || win.id === 'status';
    button.addEventListener('click', () => {
      const zoom = (layout[win.id]?.zoom ?? 1) + (i ? 0.1 : -0.1);
      savePlace(win, { zoom: Math.round(Math.max(0.6, Math.min(zoom, 2.5)) * 10) / 10 });
      arrange();
    });
  });
}

const box = win => ({ left: win.offsetLeft, top: win.offsetTop, width: win.offsetWidth, height: win.offsetHeight, k: layout[win.id]?.k ?? 1 });

/** Resizes a window from the box it had, by dragging one side or corner (n, e, s, w); the opposite one stays put. */
function stretch(win, from, sides, dx, dy) {
  const right = from.left + from.width, bottom = from.top + from.height;
  const west = sides.includes('w'), north = sides.includes('n');
  const roomX = west ? right : STAGE.width - from.left, roomY = north ? bottom - HEADER : STAGE.height - from.top;
  let width = from.width + (west ? -dx : dx), height = from.height + (north ? -dy : dy);

  if (SCALED[win.id]) {
    const wanted = Math.max(sides.match(/[ew]/) ? width / from.width : 0, sides.match(/[ns]/) ? height / from.height : 0);
    const by = Math.max(SCALED[win.id] / from.k, Math.min(wanted, roomX / from.width, roomY / from.height));
    savePlace(win, { k: from.k * by });
    resize(win);
    width = win.offsetWidth;
    height = win.offsetHeight;
  } else {
    const least = minSize(win.id);
    width = Math.max(least.width, Math.min(width, roomX));
    height = Math.max(least.height, Math.min(height, roomY));
    // A side that isn't dragged keeps following the contents
    if (sides.match(/[ew]/)) savePlace(win, { w: Math.round(width) });
    if (sides.match(/[ns]/)) savePlace(win, { h: Math.round(height) });
    resize(win);
  }
  moveTo(win, west ? right - width : from.left, north ? bottom - height : from.top);
  savePlace(win, { x: win.offsetLeft, y: win.offsetTop });
}

function setUpGrips(win) {
  const corners = ['nw', 'ne', 'sw', 'se'];
  for (const sides of SCALED[win.id] ? corners : ['n', 'e', 's', 'w', ...corners]) {
    const grip = el('div', `grip ${sides}`);
    let from, startX, startY;
    grip.addEventListener('pointerdown', event => {
      if (event.button !== 0) return;
      from = box(win);
      [startX, startY] = [event.clientX, event.clientY];
      grip.setPointerCapture(event.pointerId);
      grip.classList.add('dragging');
      bringToFront(win);
    });
    const follow = event => {
      if (grip.hasPointerCapture(event.pointerId)) stretch(win, from, sides, (event.clientX - startX) / scale, (event.clientY - startY) / scale);
    };
    grip.addEventListener('pointermove', follow);
    grip.addEventListener('pointerup', follow);
    grip.addEventListener('lostpointercapture', () => {
      grip.classList.remove('dragging');
      render();   // the winning line follows the board's size
    });
    win.append(grip);
  }
}

/** The stage keeps its 16:9 shape, centered in whatever window it gets. */
function fit() {
  scale = Math.min(innerWidth / STAGE.width, innerHeight / STAGE.height);
  const x = (innerWidth - STAGE.width * scale) / 2, y = (innerHeight - STAGE.height * scale) / 2;
  $('stage').style.transform = `translate(${x}px, ${y}px) scale(${scale})`;
}

// ---- Controls: only while someone is using the page ----

let controlsTimer;
function showControls() {
  document.body.classList.add('controls');
  clearTimeout(controlsTimer);
  controlsTimer = setTimeout(hideControls, CONTROLS_MS);
}
function hideControls() {
  clearTimeout(controlsTimer);
  if (document.querySelector('.dragging') || !$('join').hidden) controlsTimer = setTimeout(hideControls, CONTROLS_MS);
  else document.body.classList.remove('controls');
}

// ---- Drawing ----

function render() {
  arrange();   // the winning line is measured, so its window has to be showing
  if (room) {
    renderStatus();
    renderBoard();
    renderMini();
    renderTeams();
    renderTotals();
    renderDetails();
    renderEvents();
  }
  $('menu').hidden = !room;
  $('hint').hidden = !fogged();
  $('hint').textContent = 'Fog of War is on. Use the caster link from the host to see every score and who is playing what.';
  arrange();
}

function renderStatus() {
  const headline = $('headline'), clock = $('clock'), note = $('note');
  const now = Date.now();
  const at = time => new Date(time).getTime();
  const won = room.phase === 'ended' && has(room.result?.winningTeam);
  const showClock = text => { if (clock.dataset.text !== text) { clock.dataset.text = text; clock.replaceChildren(...[...text].map(c => el('span', c === ':' ? 'colon' : '', c))); } };
  headline.className = room.phase === 'ended' ? 'win' : '';
  headline.style.color = won ? teamColor(room.result.winningTeam) : '';
  if (room.phase !== 'running') showClock('');
  note.textContent = connection;

  if (room.phase === 'lobby') headline.textContent = room.preparing ? 'Picking Maps...' : 'Lobby';
  else if (room.phase === 'ended') {
    headline.textContent = won ? `${teamName(room.result.winningTeam)} Wins!` : 'Draw';
    if (!connection) note.textContent = room.result?.reason === 'timeLimit' ? 'Most tiles when time ran out' : won ? 'With a line' : '';
  } else {
    headline.textContent = room.endsAt ? 'Time Left' : 'Time Played';
    showClock(room.endsAt ? duration(at(room.endsAt) - now) : duration(now - at(room.startedAt)));
    const grace = room.graceEndsAt ? at(room.graceEndsAt) - now : 0;
    if (!connection && grace > 0) note.textContent = `Lines win in ${duration(grace)}`;
  }
}

let cells = [];
let holders = null;   // each tile's team when last drawn, to pop the ones that change hands

function buildBoard(size) {
  // In tenths of the board's em, which is 10px at normal size: resizing the board only changes that
  const pad = 6, gap = 8, band = size > 5 ? 25 : size > 3 ? 31 : 40;
  const cover = Math.floor(Math.min(740 / size - gap - 2 * pad, 830 / size - gap - band - pad));
  $('grid').style.gridTemplateColumns = `repeat(${size}, ${(cover + 2 * pad) / 10}em)`;
  cells = Array.from({ length: size * size }, (_, i) => {
    const img = el('img');
    img.alt = '';
    img.addEventListener('error', () => { img.style.visibility = 'hidden'; });
    img.addEventListener('load', () => { img.style.visibility = ''; });
    const score = el('span'), tag = el('span', 'tag');
    const row = el('span', 'band', score, tag);
    row.style.height = `${band / 10}em`;
    score.style.fontSize = tag.style.fontSize = `${size > 5 ? 1.8 : band * 0.088}em`;
    const button = el('button', 'tile', img, row);
    button.type = 'button';
    button.addEventListener('click', () => select(selected === i ? null : i));
    return { button, img, score, tag, glow: null };
  });
  $('grid').replaceChildren(...cells.map(c => c.button));
}

function renderBoard() {
  const board = room.board;
  $('grid').hidden = !board;
  $('waiting').textContent = board ? '' : 'Waiting for the game to start';
  if (!board) {
    cells = [];
    holders = null;
    $('line').style.display = 'none';
    return;
  }

  if (cells.length !== board.tiles.length) buildBoard(board.size);
  const line = room.result?.line?.tiles;
  board.tiles.forEach((tile, i) => {
    const cell = cells[i], held = has(tile.team);
    const url = coverUrl(tile);
    if (cell.img.src !== url) cell.img.src = url;
    cell.score.textContent = held ? shortScore(tile.topScore, tile.maxScore) : '';
    const tags = (tile.modifiers ?? []).map(m => MODIFIERS[m]?.[0] ?? '?');
    cell.tag.textContent = tags.length > 1 ? `${tags[0]}+${tags.length - 1}` : tags[0] ?? '';
    cell.button.style.setProperty('--team', held ? teamColor(tile.team) : 'var(--empty)');
    cell.button.classList.toggle('held', held);
    cell.button.classList.toggle('selected', selected === i);
    cell.button.classList.toggle('dim', !!line && !line.includes(i));
    cell.button.setAttribute('aria-label', tileLabel(tile));
    renderGlow(cell, teamsPlaying(i));
    if (holders && has(tile.team) && holders[i] !== tile.team && moving.matches)
      cell.button.animate({ transform: ['scale(1)', 'scale(1.08)', 'scale(1)'] }, { duration: 400, easing: 'ease-out' });
  });
  holders = board.tiles.map(t => t.team);
  renderLine(line, room.result?.winningTeam);
}

const tileLabel = tile => `${songName(tile)}, ${has(tile.team) ? `${teamName(tile.team)}, ${percent(tile.topScore, tile.maxScore)}` : 'unclaimed'}`;
const teamsPlaying = i => [...new Set(room.players.filter(p => p.playing === i && has(p.team)).map(p => p.team))].sort();

let squares = [];

/** The whole board as colored squares, like the one beside the tile info during a song. */
function renderMini() {
  const board = room.board;
  if (!board) return;
  const grid = $('mini').querySelector('.squares');
  if (squares.length !== board.tiles.length) {
    squares = board.tiles.map((_, i) => {
      const button = el('button', 'square', el('span', 'fill'));
      button.type = 'button';
      button.addEventListener('click', () => select(selected === i ? null : i));
      return { button, glow: null };
    });
    grid.style.setProperty('--size', board.size);
    grid.replaceChildren(...squares.map(s => s.button));
  }
  const line = room.result?.line?.tiles;
  board.tiles.forEach((tile, i) => {
    const { button } = squares[i], teams = teamsPlaying(i);
    button.style.setProperty('--team', has(tile.team) ? teamColor(tile.team) : 'var(--unclaimed)');
    button.classList.toggle('selected', selected === i);
    button.classList.toggle('played', teams.length > 0);
    button.classList.toggle('dim', !!line && !line.includes(i));
    button.title = songName(tile);   // there is no cover to tell it by
    button.setAttribute('aria-label', tileLabel(tile));
    renderGlow(squares[i], teams);
  });
}

/** Kept while the teams stay the same, so a snapshot doesn't restart the animation. */
function renderGlow(cell, teams) {
  const key = teams.join();
  if ((cell.glow?.dataset.teams ?? '') === key) return;
  cell.glow?.remove();
  cell.glow = null;
  if (!teams.length) return;
  cell.glow = el('span', 'glow');
  cell.glow.dataset.teams = key;
  const part = 100 / teams.length;
  cell.glow.style.setProperty('--players', `conic-gradient(${teams.map((t, i) => `${teamColor(t)} ${i * part}% ${(i + 1) * part}%`).join(', ')})`);
  if (moving.matches) cell.glow.style.animationDelay = `-${performance.now() % 3000}ms`;   // all tiles together
  cell.button.append(cell.glow);
}

function renderLine(tiles, team) {
  const svg = $('line');
  svg.style.display = tiles?.length ? '' : 'none';
  if (!tiles?.length) return;
  svg.style.setProperty('--team', teamColor(team));
  const center = i => {
    const b = cells[i].button;   // placed relative to the window, as the line is
    return [b.offsetLeft + b.offsetWidth / 2, b.offsetTop + b.offsetHeight / 2];
  };
  const [x1, y1] = center(tiles[0]), [x2, y2] = center(tiles[tiles.length - 1]);
  for (const part of svg.children)
    for (const [name, value] of Object.entries({ x1, y1, x2, y2 })) part.setAttribute(name, value);
}

function renderTeams() {
  const teams = Array.from({ length: room.settings.teamCount }, (_, team) => {
    const players = room.players.filter(p => p.team === team);
    const held = room.board?.tiles.filter(t => t.team === team).length;
    const heading = el('h2', '', teamName(team), has(held) ? el('span', '', String(held)) : null);
    const node = el('section', 'team', heading, ...players.map(p => {
      const tile = has(p.playing) ? room.board?.tiles[p.playing] : null;
      const row = el(tile ? 'button' : 'div', p.connected ? 'row' : 'row away', el('span', 'cut', p.name));
      if (tile) {
        row.type = 'button';
        row.dataset.tile = p.playing;
        row.append(el('span', 'cut small muted now', songName(tile)));
      }
      return row;
    }));
    if (!players.length) node.append(el('div', 'row muted', 'Nobody'));
    node.style.setProperty('--team', teamColor(team));
    return node;
  });
  update(document.querySelector('#teams .scroll'), teams, (old, team) => {
    old.style.cssText = team.style.cssText;
    update(old, [...team.children]);
  });
}

/** Replaces only the children that changed, so an update from the room can't swallow a click or drop the focus. */
function update(parent, children, merge = (old, child) => old.replaceWith(child)) {
  while (parent.children.length > children.length) parent.lastElementChild.remove();
  children.forEach((child, i) => {
    const old = parent.children[i];
    if (!old) parent.append(child);
    else if (!old.isEqualNode(child)) merge(old, child);
  });
}

function playerTotals() {
  const totals = new Map();
  const get = (id, name, team) => {
    if (!totals.has(id)) totals.set(id, { name, team, held: 0, cleared: 0, sum: 0, rated: 0 });
    return totals.get(id);
  };
  for (const p of room.players) if (has(p.team)) get(p.id, p.name, p.team);
  for (const tile of room.board?.tiles ?? [])
    for (const row of scoreRows(tile)) {
      const t = get(row.playerId, row.name ?? names.get(row.playerId) ?? 'Someone', row.team);
      t.cleared++;
      if (row.holder) t.held++;
      if (tile.maxScore) { t.sum += row.score / tile.maxScore; t.rated++; }
    }
  for (const t of totals.values()) t.average = t.rated ? t.sum / t.rated : 0;
  return [...totals.values()].sort((a, b) => b.held - a.held || b.average - a.average || b.cleared - a.cleared);
}

function renderTotals() {
  const cell = text => el('td', '', text);
  const partial = fogged();   // most scores are missing, so anything counted from them would be wrong
  const head = el('tr', '', ...['', 'Held', 'Cleared', 'Average'].map(t => el('th', '', t)));
  const rows = playerTotals().map(t => {
    const name = el('td', 'cut', colored(t.name, teamColor(t.team)));
    return el('tr', '', name, cell(String(t.held)), cell(partial ? '-' : String(t.cleared)),
      cell(partial || !t.rated ? '-' : `${(Math.floor(t.average * 1000) / 10).toFixed(1)}%`));
  });
  document.querySelector('#totals .scroll').replaceChildren(el('table', '', el('thead', '', head), el('tbody', '', ...rows)));
}

/** An icon from the page's own set. */
function icon(name) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  const use = document.createElementNS('http://www.w3.org/2000/svg', 'use');
  use.setAttribute('href', `#icon-${name}`);
  svg.setAttribute('aria-hidden', 'true');
  svg.append(use);
  return svg;
}

/** Laid out like the tile pop-up in the game: the same rows, sizes, colors and number formats. */
function renderDetails() {
  const tile = selected === null ? null : room.board?.tiles[selected];
  if (!tile) { selected = null; return; }
  const body = $('details').querySelector('.body');
  const scrolled = body.querySelector('.scores')?.scrollTop ?? 0;

  const cover = el('img');
  cover.alt = '';
  cover.src = coverUrl(tile);
  const difficulty = tile.difficultyLabel?.trim() || (DIFFICULTIES[tile.difficulty] ?? capital(tile.difficulty));
  const characteristic = tile.characteristic && tile.characteristic !== 'Standard' ? ` ${tile.characteristic}` : '';
  const modifiers = (tile.modifiers ?? []).map(m => MODIFIERS[m]?.[1] ?? m).join(', ');
  const mods = (tile.mods ?? []).map(m => ` [${MODS[m] ?? m}]`).join('');
  const seconds = Math.floor(tile.duration ?? 0);
  const map = el('div', 'map', cover, el('div', 'lines',
    el('div', 'title', el('h2', 'cut', songName(tile), tile.songSubName ? el('small', 'muted', ` ${tile.songSubName}`) : null),
      el('span', 'length', seconds ? `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}` : '')),
    el('div', 'artist', el('span', 'cut', tile.songAuthor ?? '', tile.mapper ? el('span', 'mapper', ` [${tile.mapper}]`) : null),
      el('span', 'bpm', tile.bpm ? `${Math.round(tile.bpm * 10) / 10} BPM` : '')),
    el('div', 'level cut', difficulty + characteristic, modifiers ? el('span', 'accent', ` [${modifiers}]`) : null, mods ? el('span', 'muted', mods) : null)));

  const s = tile.stats ?? {};
  const number = (value, decimals) => (has(value) ? value.toFixed(decimals) : '-');
  const stat = (name, label, value) => {
    const node = el('div', '', el('dt', '', icon(name), el('span', 'visually-hidden', label)), el('dd', '', value));
    node.title = label;
    return node;
  };
  const stats = el('dl', 'stats', stat('nps', 'Notes Per Second', number(s.nps, 2)), stat('notes', 'Notes', number(s.notes, 0)),
    stat('walls', 'Walls', number(s.walls, 0)), stat('bombs', 'Bombs', number(s.bombs, 0)),
    stat('njs', 'Note Jump Speed', has(s.njs) ? s.njs.toFixed(2).replace(/0$/, '') : '-'));

  const rows = scoreRows(tile).map(r => el('div', 'score',
    el('span', 'cut', colored(r.name ?? names.get(r.playerId) ?? 'Someone', teamColor(r.team))), el('span', '', percent(r.score, tile.maxScore))));
  const scores = el('div', 'scroll scores', ...(rows.length ? rows : [el('div', 'score muted', 'Unclaimed')]));

  const players = room.players.filter(p => p.playing === selected);
  const playing = el('p', 'playing cut', players.length ? el('span', 'muted', 'Playing now: ') : null);
  players.forEach((p, i) => playing.append(i ? ', ' : '', colored(p.name, teamColor(p.team))));

  body.replaceChildren(map, stats, scores, playing);
  scores.scrollTop = scrolled;
}

function select(tile) {
  selected = tile;
  if (tile !== null) {
    $('details').querySelector('.scores')?.scrollTo(0, 0);
    savePlace($('details'), { hidden: false });
  }
  render();
}

// ---- Events ----

/** A line for the feed is a list of [text, color, tile] parts, so it can be saved. A part with a tile opens it. */
function addLine(...parts) {
  feed.unshift({ at: Date.now(), parts });
  feed.length = Math.min(feed.length, FEED_LENGTH);
}

function describe(event) {
  const team = event.team ?? room.players.find(p => p.id === event.playerId)?.team;
  const who = [names.get(event.playerId) ?? 'Someone', teamColor(team)];
  const running = room.phase === 'running';
  switch (event.kind) {
    case 'gameStarted': return [['Game started']];
    case 'tileUpdated': return VERBS[event.claim] ? [who, [` ${VERBS[event.claim]} `], ...tileParts(event.tile, event.score)] : null;
    case 'gameEnded': return has(event.team) ? [[teamName(event.team), teamColor(event.team)], [' wins!']] : [['Draw']];
    case 'playerJoined': return running ? [who, [' joined']] : null;
    case 'playerLeft': return [who, [' left']];
    case 'playerKicked': return [who, [' was removed']];
    case 'teamChanged': return running && has(event.team) ? [who, [' joined '], [teamName(event.team), teamColor(event.team)]] : null;
    default: return null;
  }
}

function tileParts(index, score) {
  const tile = room.board?.tiles[index];
  if (!tile) return [['a tile']];
  return [[songName(tile), '#c8d6e5', index], [` (${percent(score, tile.maxScore)})`, '#ffd23f']];
}

/** Scores that took no tile have no event: they are the ones that are new since the last snapshot. */
function addLosingScores(before, events) {
  if (before?.phase !== 'running' || room.phase !== 'running' || before.startedAt !== room.startedAt) return;
  room.board.tiles.forEach((tile, i) => {
    for (const s of tile.scores ?? []) {
      const old = before.board.tiles[i].scores?.find(o => o.playerId === s.playerId);
      const told = events.some(e => e.kind === 'tileUpdated' && e.tile === i && e.playerId === s.playerId);
      if (told || (old && old.score >= s.score)) continue;
      addLine([s.name ?? names.get(s.playerId) ?? 'Someone', teamColor(s.team)], [' scored on '], ...tileParts(i, s.score));
    }
  });
}

const lineNodes = new WeakMap();

function lineNode(line) {
  if (!lineNodes.has(line)) {
    const time = new Date(line.at).toLocaleTimeString('en-US', { hour: 'numeric', minute: '2-digit' });
    lineNodes.set(line, el('li', '', el('span', 'muted small', `${time}  `), ...line.parts.map(([text, color, tile]) => {
      const part = colored(text, color);
      if (has(tile)) {
        // Not a button element: those can't wrap in the middle of a line
        part.setAttribute('role', 'button');
        part.tabIndex = 0;
        part.dataset.tile = tile;
      }
      return part;
    })));
  }
  return lineNodes.get(line);
}

/** Lines already there stay in place, so a new one doesn't take the focus from them. */
function renderEvents() {
  const list = document.querySelector('#events .scroll');
  const lines = feed.length ? feed.map(lineNode) : [el('li', 'muted', 'Nothing yet')];
  for (const old of [...list.children]) if (!lines.includes(old)) old.remove();
  lines.forEach((line, i) => { if (list.children[i] !== line) list.insertBefore(line, list.children[i] ?? null); });
}

// ---- Connection ----

let socket = null;
let retryTimer;
let retries = 0;

function connect() {
  clearTimeout(retryTimer);
  const ws = new WebSocket(`${location.protocol === 'https:' ? 'wss' : 'ws'}://${location.host}/watch`);
  let over = false;   // the server said why it hangs up, so trying again is pointless
  socket = ws;
  ws.addEventListener('open', () =>
    ws.send(JSON.stringify({ v: PROTOCOL_VERSION, t: 'watchRoom', d: { code: target.code, key: target.key || undefined } })));
  ws.addEventListener('message', event => {
    if (socket !== ws) return;
    const { t, d } = JSON.parse(event.data);
    if (t === 'room') onRoom(d);
    else if (t === 'leftRoom') { over = true; stop('The room has closed.'); }
    else if (t === 'error') { over = true; onError(d.code); }
  });
  ws.addEventListener('close', () => {
    if (socket !== ws || over) return;
    connection = 'Reconnecting...';
    render();
    retryTimer = setTimeout(connect, Math.min(15000, 1000 * 2 ** retries++));
  });
}

function onRoom(message) {
  const before = room, events = message.events ?? [];
  room = message.room;
  connection = '';
  retries = 0;
  $('join').hidden = true;
  try { sessionStorage.removeItem('bingo.reloaded'); } catch { /* no storage */ }

  if (!before) feed = savedFeed();
  for (const p of room.players) names.set(p.id, p.name);
  if (before && (before.startedAt !== room.startedAt)) {
    selected = null;
    holders = null;
    if (room.phase === 'running') feed = [];
  }
  addLosingScores(before, events);
  for (const event of events) {
    const parts = describe(event);
    if (parts) addLine(...parts);
  }
  saved.write('feed', { code: room.code, startedAt: room.startedAt, lines: feed });
  render();
}

function savedFeed() {
  const last = saved.read('feed', null);
  return last && last.code === room.code && last.startedAt === room.startedAt ? last.lines : [];
}

function onError(code) {
  if (code === 'unsupportedVersion') {
    // The server was updated under an open page: load the new page, once
    let reloaded = true;
    try { reloaded = sessionStorage.getItem('bingo.reloaded'); sessionStorage.setItem('bingo.reloaded', '1'); } catch { /* no storage: don't loop */ }
    if (!reloaded) { location.reload(); return; }
  }
  if (code === 'rateLimited') {
    connection = 'Reconnecting...';
    if (room) { render(); retryTimer = setTimeout(connect, 60000); return; }
  }
  stop({
    roomNotFound: room ? 'The room has closed.' : 'No room with that code.',
    wrongKey: 'That caster key isn\'t for this room. Ask the host for a new link, or leave the key empty.',
    rateLimited: 'Too many wrong codes. Try again in a minute.',
    serverFull: 'Too many overlays are watching this room.',
    unsupportedVersion: 'This page is out of date. Refresh it.',
  }[code] ?? 'The server refused the connection. Refresh the page.');
}

/** No more retries: each one would count as a wrong code. The last board stays up if there is one. */
function stop(reason) {
  connection = reason;
  if (room) render();
  else askForRoom(reason);
}

/** Drops the room on screen and its connection. */
function leave() {
  clearTimeout(retryTimer);
  const old = socket;
  socket = null;
  old?.close();
  room = null;
  selected = null;
  names = new Map();
  connection = '';
  render();
}

function askForRoom(problem = '') {
  leave();
  $('code').value = target?.code ?? '';
  $('key').value = target?.key ?? '';
  $('problem').textContent = problem;
  $('join').hidden = false;
  showControls();
  $('code').focus();
}

/** The room comes from the address after the #, which browsers never send to a server. */
function readAddress() {
  const params = new URLSearchParams(location.hash.slice(1));
  const code = (params.get('code') ?? '').trim();
  target = code ? { code, key: (params.get('key') ?? '').trim() } : null;
  if (!target) { askForRoom(); return; }
  leave();
  $('join').hidden = true;
  retries = 0;
  connect();
}

// ---- Start ----

windows.forEach(setUpWindow);
// A player in Teams and a title in Events open their tile
for (const id of ['teams', 'events']) {
  $(id).addEventListener('click', event => {
    const link = event.target.closest('[data-tile]');
    if (link) select(Number(link.dataset.tile));
  });
}
$('events').addEventListener('keydown', event => {
  if (!event.target.dataset.tile || (event.key !== 'Enter' && event.key !== ' ')) return;
  event.preventDefault();
  select(Number(event.target.dataset.tile));
});
$('reset').addEventListener('click', () => {
  for (const id of Object.keys(layout)) delete layout[id];
  saved.write('layout', layout);
  arrange();
});
$('change').addEventListener('click', () => askForRoom());
$('join').addEventListener('submit', event => {
  event.preventDefault();
  const params = new URLSearchParams({ code: $('code').value.trim() });
  if ($('key').value.trim()) params.set('key', $('key').value.trim());
  if (location.hash === `#${params}`) readAddress();
  else location.hash = params;   // so a refresh keeps the room
});
addEventListener('hashchange', readAddress);
addEventListener('resize', fit);
for (const type of ['pointermove', 'pointerdown', 'keydown']) document.addEventListener(type, showControls);
document.documentElement.addEventListener('pointerleave', hideControls);
setInterval(() => { if (room?.phase === 'running') renderStatus(); }, 250);
fit();
readAddress();
