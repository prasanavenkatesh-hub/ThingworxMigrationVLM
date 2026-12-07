// Machine Shop > Non Conformance (tab-ms-nc; prefix msNc / ms-nc-). Port of the ThingWorx mashup RE_non_conformance_mu
// (Thing RE_Crank_case_TH.getNonConformanceData). Read-only.
// Machine tabs + THIS SHIFT / TODAY / CUSTOM (production days From - To, SUBMIT) -> GET /api/machineshop/nonconformance/data:
// every reading outside its LSL / USL and every Not OK of a go / no-go gauge, newest first. Columns OPN NO, PARAMETER,
// VALUE, CELL, QR CODE, DATE TIME (ThingWorx showed the first four); Total Rows; Excel = the list as shown.
// As in ThingWorx a machine tab or THIS SHIFT / TODAY loads at once; CUSTOM loads on SUBMIT.

let msNcOptions = null;      // { machines: [{ name, hasSource, hasCells }], defaultMachine, maxRangeDays, customDefaultDaysBack }
let msNcMachine = '';
let msNcRange = 'shift';
const msNcPickers = { from: null, to: null };
let msNcSeq = 0;             // drops answers of an older request
let msNcData = null;

function msNcEsc(v) {
    return String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

async function msNcFetch(url) {
    const r = await fetch(url);
    if (!r.ok) throw new Error((await r.text()) || `HTTP ${r.status}`);
    return r.json();
}

function msNcIsoDay(d) {
    const pad = v => String(v).padStart(2, '0');
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}

// "2026-12-01T16:43:25" -> "01-12-2026 16:43:25"
function msNcFmt(s, seconds = true) {
    const m = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):?(\d{2})?/.exec(s || '');
    return m ? `${m[3]}-${m[2]}-${m[1]} ${m[4]}:${m[5]}${seconds ? ':' + (m[6] || '00') : ''}` : '';
}

function msNcNum(v) {
    return v === null || v === undefined ? '' : String(Number(v.toFixed(5)));
}

function msNcMachineInfo() {
    return msNcOptions?.machines.find(m => m.name === msNcMachine) || null;
}

async function msNcShow() {
    if (msNcOptions) return;
    try {
        msNcOptions = await msNcFetch('/api/machineshop/nonconformance/options');
    } catch (e) {
        msNcMessage(`Could not load the machines (${e.message}).`);
        return;
    }
    const names = msNcOptions.machines.map(m => m.name);
    msNcMachine = names.includes(msNcOptions.defaultMachine) ? msNcOptions.defaultMachine
        : (msNcOptions.machines.find(m => m.hasSource) || msNcOptions.machines[0] || {}).name || '';
    msNcBuildControls();
    msNcSelectMachine(msNcMachine);
}

function msNcBuildControls() {
    const tabs = document.getElementById('msNcTabs');
    tabs.innerHTML = msNcOptions.machines.map(m =>
        `<button type="button" class="ms-pdi-tab${m.hasSource ? '' : ' ms-gid-tab-empty'}" data-machine="${msNcEsc(m.name)}"
            title="${m.hasSource ? '' : 'No data source for this machine'}">${msNcEsc(m.name)}</button>`).join('');
    tabs.querySelectorAll('button').forEach(b => b.addEventListener('click', () => {
        if (b.dataset.machine !== msNcMachine) msNcSelectMachine(b.dataset.machine);
    }));

    document.querySelectorAll('#msNcRanges button').forEach(b => b.addEventListener('click', () => {
        msNcRange = b.dataset.range;
        msNcSyncRange();
        if (msNcRange !== 'custom') msNcLoad();
    }));

    const today = currentProductionDayRange().start;
    const from = new Date(today);
    from.setDate(from.getDate() - (msNcOptions.customDefaultDaysBack || 0));
    const pick = (id, def) => flatpickr(id, { dateFormat: 'd-m-Y', defaultDate: def, maxDate: today, disableMobile: true });
    msNcPickers.from = pick('#msNcFrom', from);
    msNcPickers.to = pick('#msNcTo', today);

    document.getElementById('msNcSubmit').addEventListener('click', msNcLoad);
    document.getElementById('msNcExcel').addEventListener('click', msNcDownload);
    msNcSyncRange();
}

function msNcSyncRange() {
    document.querySelectorAll('#msNcRanges button').forEach(b => b.classList.toggle('active', b.dataset.range === msNcRange));
    document.getElementById('msNcDates').hidden = msNcRange !== 'custom';
}

function msNcSelectMachine(name) {
    msNcMachine = name;
    document.querySelectorAll('#msNcTabs button').forEach(b => b.classList.toggle('active', b.dataset.machine === name));
    msNcLoad();
}

function msNcMessage(text) {
    document.getElementById('msNcNote').textContent = text || '';
}

async function msNcLoad() {
    const info = msNcMachineInfo();
    if (!info) return;
    const seq = ++msNcSeq;
    if (!info.hasSource) {
        msNcRender(null);
        msNcMessage('No data source for this machine (none in ThingWorx either).');
        return;
    }
    const params = new URLSearchParams({ machine: msNcMachine, range: msNcRange });
    if (msNcRange === 'custom') {
        const f = msNcPickers.from.selectedDates[0], t = msNcPickers.to.selectedDates[0];
        if (!f || !t) { msNcMessage('Pick the From and To dates.'); return; }
        if (t < f) { msNcMessage('From must not be after To.'); return; }
        const days = Math.round((t - f) / 86400000) + 1;
        if (days > msNcOptions.maxRangeDays) { msNcMessage(`Select at most ${msNcOptions.maxRangeDays} days.`); return; }
        params.set('from', msNcIsoDay(f));
        params.set('to', msNcIsoDay(t));
    }
    msNcMessage('Loading…');
    let d;
    try {
        d = await msNcFetch(`/api/machineshop/nonconformance/data?${params}`);
    } catch (e) {
        if (seq === msNcSeq) { msNcRender(null); msNcMessage(`Could not load the data (${e.message}).`); }
        return;
    }
    if (seq !== msNcSeq) return;
    msNcRender(d);
    msNcMessage(d.truncated ? `Showing the newest ${d.maxRows} rows only (MachineShop:NonConformance:MaxRows) - pick a shorter range.`
        : !info.hasCells ? 'This machine has no cell data.' : '');
}

function msNcRender(d) {
    msNcData = d;
    document.getElementById('msNcMachineName').textContent = msNcMachine;
    document.getElementById('msNcWindow').textContent = d
        ? `${msNcFmt(d.from, false)} - ${msNcFmt(d.to, false)}${d.shift && d.shift !== 'N/A' ? ` (Shift ${d.shift})` : ''}` : '';
    document.getElementById('msNcTotal').textContent = d ? d.rows.length : 0;
    document.getElementById('msNcExcel').disabled = !d || !d.rows.length;
    const grid = document.getElementById('msNcGrid');
    const showCells = !d || d.hasCells;
    const head = `<tr><th>OPN NO</th><th>PARAMETER</th><th>VALUE</th>${showCells ? '<th>CELL</th>' : ''}<th>QR CODE</th><th>DATE TIME</th></tr>`;
    const span = showCells ? 6 : 5;
    const body = !d ? '' : d.rows.map(r => `<tr>
        <td class="ms-nc-code">${msNcEsc(r.processCode)}</td>
        <td class="ms-nc-param">${msNcEsc(r.description)}<span class="ms-nc-limits">${msNcLimits(r)}</span></td>
        <td class="ms-nc-val">${msNcEsc(r.value)}</td>
        ${showCells ? `<td>${msNcEsc(r.cell || '-')}</td>` : ''}
        <td class="ms-nc-qr">${msNcEsc(r.qrCode || '-')}</td>
        <td class="ms-nc-time">${msNcFmt(r.readTime)}</td>
    </tr>`).join('');
    const empty = !d ? '' : `<tr><td colspan="${span}" class="ms-nc-empty">No non-conforming readings in this period</td></tr>`;
    grid.innerHTML = `<table class="ms-nc-table"><thead>${head}</thead><tbody>${body || empty}</tbody></table>`;
}

// "LSL 6.999 - USL 7.003" (ThingWorx appended LSL and USL to the description); go / no-go gauges: "OK / Not OK".
function msNcLimits(r) {
    if (r.isAttribute) return 'OK / Not OK';
    return [r.lsl !== null ? `LSL ${msNcNum(r.lsl)}` : '', r.usl !== null ? `USL ${msNcNum(r.usl)}` : ''].filter(Boolean).join(' - ');
}

async function msNcDownload() {
    const d = msNcData;
    if (!d || !d.rows.length) return;
    const workbook = new ExcelJS.Workbook();
    const sheet = workbook.addWorksheet('Non Conformance');
    sheet.addRow([`Non Conformance Parameter List - ${d.machine}`]).font = { bold: true, size: 13 };
    sheet.addRow([`From: ${msNcFmt(d.from)}`, `To: ${msNcFmt(d.to)}`, `Shift: ${d.shift}`, `Total Rows: ${d.rows.length}`]);
    sheet.addRow([]);
    const cols = ['OPN NO', 'PARAMETER', 'LSL', 'USL', 'VALUE', ...(d.hasCells ? ['CELL'] : []), 'QR CODE', 'DATE TIME'];
    const head = sheet.addRow(cols);
    head.font = { bold: true };
    head.eachCell(c => { c.fill = { type: 'pattern', pattern: 'solid', fgColor: { argb: 'FFEEF2F7' } }; });
    d.rows.forEach(r => {
        sheet.addRow([r.processCode, r.description,
            r.isAttribute ? '' : r.lsl, r.isAttribute ? '' : r.usl,
            r.isAttribute ? r.value : r.reading,
            ...(d.hasCells ? [r.cell || ''] : []), r.qrCode || '', msNcFmt(r.readTime)]);
    });
    [14, 48, 10, 10, 10, ...(d.hasCells ? [10] : []), 24, 20].forEach((w, i) => { sheet.getColumn(i + 1).width = w; });
    sheet.views = [{ state: 'frozen', ySplit: head.number }];
    const day = (d.from || '').slice(0, 10);
    await downloadWorkbook(workbook, `Non_Conformance_${d.machine}_${d.range}_${day}.xlsx`.replace(/\s+/g, ''));
}
