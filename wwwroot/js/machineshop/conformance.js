// Machine Shop > Conformance (tab-ms-cf; prefix msCf / ms-cf-). Port of the ThingWorx mashup RE_Gauge_ConfNonConf_MU
// (Thing RE_GaugingReport_DB_TH.getGaugeConfNonConfChart / getGaugeConfNonConfMonthlyChart / getConfSummaryTable). Read-only.
// Machine tabs + Cell / INSPECTOR-OPERATOR / Critical - Non Critical / From - To (production days) + SUBMIT
// -> GET /api/machineshop/conformance/data. Four line charts: conforming % and non-conforming % per day of the range and
// per month of the financial year. Summary = the per-day table (readings, parts, OK, OK %, NOK, NOK %) with Excel.
// As in ThingWorx the charts load on SUBMIT; a machine tab click loads too (ThingWorx waited for SUBMIT).

let msCfOptions = null;      // { machines: [{ name, hasSource, hasCells }], defaultMachine, cells, maxRangeDays, defaultDaysBack }
let msCfMachine = '';
const msCfPickers = { from: null, to: null };
let msCfSeq = 0;             // drops answers of an older request
let msCfData = null;
let msCfCharts = [];
const MS_CF_MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

function msCfEsc(v) {
    return String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

async function msCfFetch(url) {
    const r = await fetch(url);
    if (!r.ok) throw new Error((await r.text()) || `HTTP ${r.status}`);
    return r.json();
}

function msCfIsoDay(d) {
    const pad = v => String(v).padStart(2, '0');
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}

// "2026-12-01T00:00:00" -> parts
function msCfParts(s) {
    const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(s || '');
    return m ? { y: +m[1], mo: +m[2], d: +m[3] } : null;
}
function msCfDayLabel(s) { const p = msCfParts(s); return p ? `${String(p.d).padStart(2, '0')}/${String(p.mo).padStart(2, '0')}` : ''; }
function msCfDayFull(s) { const p = msCfParts(s); return p ? `${String(p.d).padStart(2, '0')}-${String(p.mo).padStart(2, '0')}-${p.y}` : ''; }
function msCfMonthLabel(s) { const p = msCfParts(s); return p ? `${MS_CF_MONTHS[p.mo - 1]} ${p.y}` : ''; }
function msCfPct(v) { return v === null || v === undefined ? '–' : `${Number(v.toFixed(2))} %`; }

function msCfMachineInfo() {
    return msCfOptions?.machines.find(m => m.name === msCfMachine) || null;
}

// Loading overlay over the charts (also disables SUBMIT so a slow load is not started twice).
function msCfSetLoading(on, text) {
    const box = document.getElementById('msCfLoading');
    box.hidden = !on;
    box.querySelector('.ms-cf-loading-text').textContent = text || 'Loading…';
    document.getElementById('msCfSubmit').disabled = on;
}

async function msCfShow() {
    if (msCfOptions) { msCfResize(); return; }
    msCfSetLoading(true, 'Loading machines…');
    try {
        msCfOptions = await msCfFetch('/api/machineshop/conformance/options');
    } catch (e) {
        msCfSetLoading(false);
        msCfMessage(`Could not load the machines (${e.message}).`);
        return;
    }
    msCfSetLoading(false);
    const names = msCfOptions.machines.map(m => m.name);
    msCfMachine = names.includes(msCfOptions.defaultMachine) ? msCfOptions.defaultMachine
        : (msCfOptions.machines.find(m => m.hasSource) || msCfOptions.machines[0] || {}).name || '';
    msCfBuildControls();
    msCfSelectMachine(msCfMachine);
}

function msCfBuildControls() {
    const tabs = document.getElementById('msCfTabs');
    tabs.innerHTML = msCfOptions.machines.map(m =>
        `<button type="button" class="ms-pdi-tab${m.hasSource ? '' : ' ms-gid-tab-empty'}" data-machine="${msCfEsc(m.name)}"
            title="${m.hasSource ? '' : 'No data source for this machine'}">${msCfEsc(m.name)}</button>`).join('');
    tabs.querySelectorAll('button').forEach(b => b.addEventListener('click', () => {
        if (b.dataset.machine !== msCfMachine) msCfSelectMachine(b.dataset.machine);
    }));

    document.getElementById('msCfCell').innerHTML = '<option value="0">ALL CELLS</option>'
        + msCfOptions.cells.map(c => `<option value="${c}">CELL${c}</option>`).join('');
    document.getElementById('msCfCell').value = String(msCfOptions.cells[0] ?? 0);   // ThingWorx opened on CELL1

    // ThingWorx getWeekAgoDate: the range opens on the last 7 days up to today.
    const today = currentProductionDayRange().start;
    const from = new Date(today);
    from.setDate(from.getDate() - (msCfOptions.defaultDaysBack || 0));
    const pick = (id, def) => flatpickr(id, { dateFormat: 'd-m-Y', defaultDate: def, maxDate: today, disableMobile: true });
    msCfPickers.from = pick('#msCfFrom', from);
    msCfPickers.to = pick('#msCfTo', today);

    document.getElementById('msCfSubmit').addEventListener('click', msCfLoad);
    document.getElementById('msCfSummary').addEventListener('click', msCfOpenSummary);
    document.getElementById('msCfExcel').addEventListener('click', msCfDownload);
    document.getElementById('msCfModalClose').addEventListener('click', msCfCloseSummary);
    document.getElementById('msCfModal').addEventListener('click', e => { if (e.target.id === 'msCfModal') msCfCloseSummary(); });
    document.addEventListener('keydown', e => {
        if (e.key === 'Escape' && document.getElementById('msCfModal').classList.contains('open')) msCfCloseSummary();
    });
}

function msCfSelectMachine(name) {
    msCfMachine = name;
    document.querySelectorAll('#msCfTabs button').forEach(b => b.classList.toggle('active', b.dataset.machine === name));
    const info = msCfMachineInfo();
    const cell = document.getElementById('msCfCell');
    cell.disabled = !info || !info.hasCells;
    cell.title = cell.disabled ? 'This machine has no cell data' : 'Cell';
    msCfLoad();
}

function msCfMessage(text) {
    document.getElementById('msCfNote').textContent = text || '';
}

async function msCfLoad() {
    const info = msCfMachineInfo();
    if (!info) return;
    const seq = ++msCfSeq;
    const critical = document.getElementById('msCfCritical').checked;
    const nonCritical = document.getElementById('msCfNonCritical').checked;
    if (!critical && !nonCritical) { msCfMessage('Choose Critical, Non Critical or both.'); return; }
    const f = msCfPickers.from.selectedDates[0], t = msCfPickers.to.selectedDates[0];
    if (!f || !t) { msCfMessage('Pick the From and To dates.'); return; }
    if (t < f) { msCfMessage('From must not be after To.'); return; }
    const days = Math.round((t - f) / 86400000) + 1;
    if (days > msCfOptions.maxRangeDays) { msCfMessage(`Select at most ${msCfOptions.maxRangeDays} days.`); return; }
    const params = new URLSearchParams({
        machine: msCfMachine, role: document.getElementById('msCfRole').value,
        cell: info.hasCells ? document.getElementById('msCfCell').value : '0',
        critical, nonCritical, from: msCfIsoDay(f), to: msCfIsoDay(t)
    });
    msCfMessage(info.hasSource ? '' : 'No data source for this machine (none in ThingWorx either).');
    if (info.hasSource) msCfSetLoading(true, `Loading ${msCfMachine}…`);
    let d;
    try {
        d = await msCfFetch(`/api/machineshop/conformance/data?${params}`);
    } catch (e) {
        if (seq === msCfSeq) { msCfSetLoading(false); msCfRender(null); msCfMessage(`Could not load the data (${e.message}).`); }
        return;
    }
    if (seq !== msCfSeq) return;
    msCfSetLoading(false);
    msCfRender(d);
    if (!d.hasSource) return;
    const read = d.days.some(p => p.readings) || d.months.some(p => p.readings);
    msCfMessage(!read ? 'No readings for this selection.' : !d.hasCells ? 'This machine has no cell data.' : '');
}

function msCfSelectionText(d) {
    const crit = d.critical && d.nonCritical ? 'Critical + Non Critical' : d.critical ? 'Critical' : 'Non Critical';
    const cell = !d.hasCells ? '' : d.cell ? ` · CELL${d.cell}` : ' · ALL CELLS';
    return `${d.role.toUpperCase()}${cell} · ${crit} · ${msCfDayFull(d.fromDay)} - ${msCfDayFull(d.toDay)}`;
}

function msCfRender(d) {
    msCfData = d;
    document.getElementById('msCfMachineName').textContent = msCfMachine;
    document.getElementById('msCfWindow').textContent = d ? msCfSelectionText(d) : '';
    document.getElementById('msCfSummary').disabled = !d || !d.hasSource;
    msCfDrawCharts();
}

function msCfDestroyCharts() {
    msCfCharts.forEach(c => c.destroy());
    msCfCharts = [];
}

// Chart colours from the CSS tokens (re-read on every draw, so a theme switch only needs a redraw).
function msCfColors() {
    const css = getComputedStyle(document.querySelector('.ms-cf'));
    const v = (name, fallback) => css.getPropertyValue(name).trim() || fallback;
    return {
        text: v('--ms-pdi-muted', '#9aa4b2'), grid: v('--ms-pdi-border', '#2c3441'),
        ok: v('--ms-pdi-ok', '#34d399'), nok: v('--ms-pdi-nok', '#f87171')
    };
}

function msCfDrawCharts() {
    msCfDestroyCharts();
    const d = msCfData;
    const col = msCfColors();
    const days = d ? d.days : [], months = d ? d.months : [];
    const dayLabels = days.map(p => msCfDayLabel(p.date)), monthLabels = months.map(p => msCfMonthLabel(p.date));
    msCfCharts = [
        msCfLineChart('msCfChartDayOk', dayLabels, days, 'okPercent', 'Conformance %', col.ok, col, 'Date'),
        msCfLineChart('msCfChartDayNok', dayLabels, days, 'nokPercent', 'Non Conformance %', col.nok, col, 'Date'),
        msCfLineChart('msCfChartMonthOk', monthLabels, months, 'okPercent', 'Conformance %', col.ok, col, 'Month'),
        msCfLineChart('msCfChartMonthNok', monthLabels, months, 'nokPercent', 'Non Conformance %', col.nok, col, 'Month')
    ];
}

// ThingWorx ptcs-chart-line: x = Date, y = Percentage (0..100), values shown above the markers. Days / months without
// readings are gaps (null).
function msCfLineChart(id, labels, points, key, label, color, col, xTitle) {
    const values = points.map(p => p[key]);
    return new Chart(document.getElementById(id), {
        type: 'line',
        data: {
            labels,
            datasets: [{
                label, data: values, borderColor: color, backgroundColor: color,
                pointRadius: 4, pointHoverRadius: 6, borderWidth: 2, tension: 0, spanGaps: false
            }]
        },
        options: {
            responsive: true, maintainAspectRatio: false, animation: false,
            plugins: {
                legend: { display: false },
                tooltip: {
                    callbacks: {
                        label: ctx => {
                            const p = points[ctx.dataIndex];
                            return [`${label}: ${msCfPct(p[key])}`, `Readings: ${p.readings} (OK ${p.ok}, NOK ${p.nok})`, `Parts: ${p.parts}`];
                        }
                    }
                }
            },
            scales: {
                x: { title: { display: true, text: xTitle, color: col.text }, ticks: { color: col.text }, grid: { color: col.grid } },
                y: {
                    min: 0, max: 100, title: { display: true, text: '%', color: col.text },
                    ticks: { color: col.text, stepSize: 25 }, grid: { color: col.grid }
                }
            }
        }
    });
}

function msCfRetheme() {
    if (msCfOptions && document.getElementById('tab-ms-cf')?.classList.contains('active')) msCfDrawCharts();
}

function msCfResize() {
    msCfCharts.forEach(c => c.resize());
}

// Summary pop-up (ThingWorx RE_MS_ConfSummaryTable_MU: Date, Produced Qty, OK Qty, OK %, NOK Qty, NOK %). Counts are
// readings; Parts = distinct QR codes.
function msCfOpenSummary() {
    const d = msCfData;
    if (!d) return;
    document.getElementById('msCfModalSub').textContent = `${d.machine} · ${msCfSelectionText(d)}`;
    const tot = d.days.reduce((a, p) => ({ readings: a.readings + p.readings, ok: a.ok + p.ok, nok: a.nok + p.nok }),
        { readings: 0, ok: 0, nok: 0 });
    const pct = (n, all) => all ? msCfPct(Math.round(n * 10000 / all) / 100) : '–';
    const rows = d.days.map(p => `<tr>
        <td>${msCfDayFull(p.date)}</td>
        <td>${p.readings || '–'}</td><td>${p.readings ? p.parts : '–'}</td>
        <td>${p.readings ? p.ok : '–'}</td><td>${msCfPct(p.okPercent)}</td>
        <td class="${p.nok ? 'ms-cf-nok' : ''}">${p.readings ? p.nok : '–'}</td><td class="${p.nok ? 'ms-cf-nok' : ''}">${msCfPct(p.nokPercent)}</td>
    </tr>`).join('');
    document.getElementById('msCfModalBody').innerHTML = `<table class="ms-cf-table">
        <thead><tr><th>DATE</th><th>READINGS</th><th>PARTS</th><th>OK</th><th>OK %</th><th>NOK</th><th>NOK %</th></tr></thead>
        <tbody>${rows}</tbody>
        <tfoot><tr><td>TOTAL</td><td>${tot.readings}</td><td></td><td>${tot.ok}</td><td>${pct(tot.ok, tot.readings)}</td>
            <td>${tot.nok}</td><td>${pct(tot.nok, tot.readings)}</td></tr></tfoot></table>`;
    document.getElementById('msCfModal').classList.add('open');
}

function msCfCloseSummary() {
    document.getElementById('msCfModal').classList.remove('open');
}

async function msCfDownload() {
    const d = msCfData;
    if (!d) return;
    const workbook = new ExcelJS.Workbook();
    const add = (name, title, points, labelOf) => {
        const sheet = workbook.addWorksheet(name);
        sheet.addRow([`${title} - ${d.machine}`]).font = { bold: true, size: 13 };
        sheet.addRow([msCfSelectionText(d)]);
        sheet.addRow([]);
        const head = sheet.addRow([name === 'Daily' ? 'Date' : 'Month', 'Readings', 'Parts', 'OK', 'OK %', 'NOK', 'NOK %']);
        head.font = { bold: true };
        head.eachCell(c => { c.fill = { type: 'pattern', pattern: 'solid', fgColor: { argb: 'FFEEF2F7' } }; });
        points.forEach(p => sheet.addRow([labelOf(p.date), p.readings, p.parts, p.ok, p.okPercent ?? '', p.nok, p.nokPercent ?? '']));
        [14, 11, 9, 9, 9, 9, 9].forEach((w, i) => { sheet.getColumn(i + 1).width = w; });
        sheet.views = [{ state: 'frozen', ySplit: head.number }];
    };
    add('Daily', 'Conformance Summary', d.days, msCfDayFull);
    add('Monthly', 'Monthly Conformance', d.months, msCfMonthLabel);
    await downloadWorkbook(workbook, `Conformance_${d.machine}_${d.role}_${d.fromDay.slice(0, 10)}_${d.toDay.slice(0, 10)}.xlsx`.replace(/\s+/g, ''));
}
