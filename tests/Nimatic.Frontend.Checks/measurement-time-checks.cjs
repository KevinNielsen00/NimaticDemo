// Optional Node.js regression check of the actual browser JS formatter.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const values = new Map();
const context = {
    window: {},
    localStorage: {
        getItem: key => values.get(key) ?? null,
        setItem: (key, value) => values.set(key, value)
    },
    document: {
        documentElement: { classList: { toggle() {} }, setAttribute() {} },
        body: { classList: { toggle() {} } },
        addEventListener() {}
    }
};
vm.runInNewContext(fs.readFileSync(path.join(__dirname, '../../Frontend/wwwroot/app.js'), 'utf8'), context);
const manager = context.window.timeZoneManager;
const dates = ['2026-03-29T00:59:59Z', '2026-03-29T01:00:00Z', '2026-10-25T01:00:00Z', '2026-12-28T15:15:12Z'];
const expected = (date, timeZone) => new Date(date).toLocaleString('da-DK', {
    timeZone, year: 'numeric', month: '2-digit', day: '2-digit',
    hour: '2-digit', minute: '2-digit', second: '2-digit'
});
for (const zone of ['Europe/Copenhagen', 'UTC', 'Europe/London', 'America/New_York']) {
    manager.setTimeZone(zone);
    assert.deepEqual(Array.from(manager.formatDateTimes(dates)), dates.map(date => expected(date, zone)));
    assert.equal(manager.formatDateTime(dates[0]), expected(dates[0], zone));
    console.log(`PASS ${zone}: batch matches existing formatting, including DST boundary`);
}
values.clear();
assert.deepEqual(Array.from(manager.formatDateTimes([])), []);
assert.equal(manager.formatDateTime(dates[0]), expected(dates[0], 'Europe/Copenhagen'));
console.log('PASS empty batch and default timezone');
