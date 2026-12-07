// =============================================================================================
// overall-safety.js - Dashboards > Overall Safety Monitoring (tab-dashboard-1, prefix osd).
// Port of the ThingWorx mashups RE_OverallLayout_MU (plant map + SYSTEM grid) and
// RE_OverallLayout_Child_MU (one area card per PlantArea, tiles = RE_OverallLayout_Child_Tab_MU).
// Data: GET /api/overallsafety/status (port of RE_SafetyHelper_TH GetPannelInfo + GetOverAll,
// Modules/OverallSafety/; values from Kepware over OPC UA - shared KepwareOpcUa connection), polled every RefreshSeconds while the tab is open; area header click ->
// GET /api/overallsafety/tags?area= (GetPannelTAGInfo). Which tiles each area has and which tags
// they check is configured in appsettings.json -> OverallSafety.
//
// Tile colour (user, 2026-12-04): grey = no data, green = good, red = bad.
// =============================================================================================

const OSD_CANVAS_W = 1800;
const OSD_CANVAS_H = 900;

// Tile / SYSTEM row types -> picture + default label.
const OSD_TYPES = {
    hydrant:      { img: 'assets/overallsafety/hydrant.png',      label: 'Fire Hydrant' },
    ecall:        { img: 'assets/overallsafety/ecall.png',        label: 'E-Call Point System' },
    extinguisher: { img: 'assets/overallsafety/extinguisher.png', label: 'Fire Extinguisher' },
    lpg:          { img: 'assets/overallsafety/lpg.png',          label: 'LPG' },
    co2:          { img: 'assets/overallsafety/co2.png',          label: 'CO2 Flooding' }
};

// Plant areas = the PlantArea parameter of each RE_OverallLayout_Child_MU in the mashup.
// Header icons are Material Symbols stand-ins: the ThingWorx area icons (RE_ORG_Layout_*) were not
// exported.
const OSD_AREAS = {
    'VA':          { label: 'Vehicle Assembly', icon: 'two_wheeler' },
    'EA':          { label: 'Engine Assembly',  icon: 'settings' },
    'MS':          { label: 'Machine Shop',     icon: 'precision_manufacturing' },
    'PS1':         { label: 'Paint Shop 1',     icon: 'format_paint' },
    'PS2':         { label: 'Paint Shop 2',     icon: 'format_paint' },
    'CANTEEN':     { label: 'Canteen',          icon: 'restaurant' },
    'CKD':         { label: 'CKD',              icon: 'inventory_2' },
    'RO_ETP_STP':  { label: 'RO, ETP & STP',    icon: 'water_drop' },
    'LPG YARD':    { label: 'LPG Yard',         icon: 'propane_tank' },
    'FIREHYDRANT': { label: 'FH Room',          icon: 'fire_hydrant' },
    'MRS':         { label: 'MRS',              icon: 'electrical_services' },
    'EV':          { label: 'EV Building',      icon: 'electric_moped' }
};

// SYSTEM row click targets. ThingWorx opened the URL returned by GetSelectedOverAllRow ("NA" =
// nothing); here the rows with a screen of their own open that tab.
const OSD_SYSTEM_TABS = { hydrant: 'fire-hydrant', lpg: 'gas-leak' };

let osdTimer = null;
let osdResizeBound = false;
let osdLoading = false;

function osdEsc(s) {
    return String(s ?? '').replace(/[&<>"']/g, c =>
        ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

// Called from switchTab('dashboard-1').
function osdShow() {
    if (!osdResizeBound) {
        window.addEventListener('resize', osdFit);
        osdResizeBound = true;
    }
    osdFit();
    osdStop();
    osdLoad();
}

// Called from switchTab() for every tab change: poll only while this tab is open.
function osdStop() {
    if (osdTimer) clearTimeout(osdTimer);
    osdTimer = null;
}

async function osdLoad() {
    if (osdLoading) return;
    osdLoading = true;
    let refresh = 5;
    try {
        const res = await fetch('/api/overallsafety/status');
        if (!res.ok) throw new Error('HTTP ' + res.status);
        const data = await res.json();
        refresh = data.refreshSeconds || refresh;
        osdRender(data);
        osdSetBadge(data.lastReceived ? 'live' : 'nodata', data.lastReceived);
    } catch (e) {
        console.warn('Overall Safety: status request failed', e);
        osdSetBadge('error');
    } finally {
        osdLoading = false;
        const pane = document.getElementById('tab-dashboard-1');
        if (pane && pane.classList.contains('active')) {
            osdStop();
            osdTimer = setTimeout(osdLoad, refresh * 1000);
        }
    }
}

function osdSetBadge(state, lastReceived) {
    const badge = document.getElementById('osdStatusBadge');
    if (!badge) return;
    const map = {
        live:   ['Live', 'live', lastReceived ? 'Last data from Kepware (OPC UA): ' + new Date(lastReceived).toLocaleString() : ''],
        nodata: ['No Kepware data', 'nodata', 'Nothing received from Kepware (OPC UA) since the app started'],
        error:  ['Offline', 'error', 'The server did not answer']
    };
    const [text, cls, tip] = map[state] || map.error;
    badge.textContent = text;
    badge.className = 'osd-status-badge ' + cls;
    badge.title = tip;
}

function osdRender(data) {
    Object.keys(OSD_AREAS).forEach(code => {
        const body = document.querySelector(`.osd-card[data-area="${code}"] .osd-card-body`);
        if (!body) return;
        const tiles = (data && data.areas && data.areas[code]) || [];
        body.innerHTML = tiles.map(osdTileHtml).join('');
    });

    const rows = document.getElementById('osdSystemRows');
    if (rows) {
        rows.innerHTML = ((data && data.systems) || []).map(osdSystemRowHtml).join('');
    }
}

function osdTileHtml(tile) {
    const type = OSD_TYPES[tile.type] || { img: '', label: tile.type };
    const label = tile.label || type.label;
    const cls = tile.status === 'good' ? 'good' : tile.status === 'bad' ? 'bad' : 'nodata';
    const stateText = cls === 'good' ? 'Good' : cls === 'bad' ? 'Bad' : 'No data';
    const msg = cls === 'nodata' ? '' : (tile.message || '');
    const tip = `${label}: ${stateText}${msg ? ' - ' + msg : ''}`;
    return `<div class="osd-tile ${cls}" title="${osdEsc(tip)}">
                <img src="${osdEsc(type.img)}" alt="${osdEsc(label)}">
                ${msg ? `<div class="osd-tile-msg">${osdEsc(msg)}</div>` : ''}
            </div>`;
}

function osdStateHtml(state, what) {
    const map = {
        good:    ['good',    'check',         'OK'],
        bad:     ['bad',     'close',         'Not OK'],
        unknown: ['unknown', 'question_mark', 'Unknown']
    };
    const [cls, icon, text] = map[state] || ['nodata', 'remove', 'No data'];
    return `<span class="osd-state ${cls}" title="${osdEsc(what + ': ' + text)}">
                <span class="material-symbols-outlined">${icon}</span>
            </span>`;
}

function osdSystemRowHtml(row) {
    const type = OSD_TYPES[row.type] || { img: '', label: row.type };
    const label = row.label || type.label;
    const tab = OSD_SYSTEM_TABS[row.type];
    const click = tab ? ` onclick="switchTab('${tab}')" title="Open ${osdEsc(label)} dashboard"` : '';
    return `<div class="osd-system-row${tab ? ' link' : ''}"${click}>
                <img src="${osdEsc(type.img)}" alt="">
                <span>${osdEsc(label)}</span>
                ${osdStateHtml(row.live, 'Live')}
                ${osdStateHtml(row.health, 'Health')}
            </div>`;
}

// Scale the fixed 1800 x 900 canvas to the pane (width and height), like the Gas Leak canvas.
function osdFit() {
    const pane = document.getElementById('tab-dashboard-1');
    if (!pane || !pane.classList.contains('active')) return;
    const wrap = document.getElementById('osdCanvasWrap');
    const scaler = document.getElementById('osdCanvasScaler');
    const canvas = document.getElementById('osdCanvas');
    if (!wrap || !scaler || !canvas) return;
    const scale = Math.min(wrap.clientWidth / OSD_CANVAS_W, wrap.clientHeight / OSD_CANVAS_H);
    if (!isFinite(scale) || scale <= 0) return;
    canvas.style.transform = `scale(${scale})`;
    scaler.style.width = (OSD_CANVAS_W * scale) + 'px';
    scaler.style.height = (OSD_CANVAS_H * scale) + 'px';
}

// Area header click: tag list pop-up (ThingWorx GetPannelTAGInfo -> RE_OverallLayout_ChildTag_Info_M).
// ThingWorx listed only the BAD-quality tags; here every tag of the area with value and quality.
async function osdOpenArea(code) {
    const area = OSD_AREAS[code];
    if (!area) return;
    const body = document.getElementById('osdModalBody');
    document.getElementById('osdModalTitle').textContent = area.label;
    body.innerHTML = '<div class="osd-modal-empty">Loading...</div>';
    document.getElementById('osdModal').classList.add('open');

    try {
        const res = await fetch('/api/overallsafety/tags?area=' + encodeURIComponent(code));
        if (!res.ok) throw new Error('HTTP ' + res.status);
        const tags = await res.json();
        if (!tags.length) {
            body.innerHTML = '<div class="osd-modal-empty">No tags are connected for this area yet.</div>';
            return;
        }
        body.innerHTML = `<table>
            <thead><tr><th>Tag</th><th>Value</th><th>Quality</th><th>Last received</th></tr></thead>
            <tbody>${tags.map(t => `<tr>
                <td title="${osdEsc(t.tagId)}">${osdEsc(t.name)}</td>
                <td>${t.value == null ? '--' : osdEsc(t.value)}</td>
                <td><span class="osd-quality ${osdEsc(String(t.quality).toLowerCase())}">${osdEsc(t.quality)}</span></td>
                <td>${t.received ? osdEsc(new Date(t.received).toLocaleString()) : '--'}</td>
            </tr>`).join('')}</tbody></table>`;
    } catch (e) {
        body.innerHTML = '<div class="osd-modal-empty">Could not load the tags (' + osdEsc(e.message) + ').</div>';
    }
}

function osdCloseModal() {
    document.getElementById('osdModal').classList.remove('open');
}
