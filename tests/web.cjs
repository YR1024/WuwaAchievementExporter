// Synthetic-only tests: no game, account data, or private capture required.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { parseHTML } = require('linkedom');
const root = path.resolve(__dirname, '..');
const read = p => fs.readFileSync(path.join(root, p), 'utf8');
const key = 'wuwa-achievement-manager-3.8-completed';
const synthetic = { AchievementInfoResponse: {
  achievement_finished_star: 10, finished_achievement_num: 2,
  achievement_group_info_list: [{ achievement_entry_list: [
    { id: 100101, finish_time: 1, is_receive: true },
    { id: 200141, finish_time: 1, is_receive: true },
    { id: 300170, progress: { cur_progress: 46, total_progress: 50 } }
  ] }]
} };
function boot(storage = new Map(), latest = null, id = null, search = '', blocked = false) {
  const { document, window: dom } = parseHTML(read('web/index.html'));
  const downloads = [];
  const context = { document, URLSearchParams, console,
    Blob: class { constructor(parts) { this.parts = parts; } },
    URL: { createObjectURL: blob => { downloads.push(JSON.parse(blob.parts.join(''))); return 'blob:test'; }, revokeObjectURL() {} },
    window: { location: { search }, __WUWA_LATEST_CAPTURE__: latest,
      __WUWA_LATEST_CAPTURE_META__: id ? { id, autoImport: true } : null },
    localStorage: {
      getItem: k => { if (blocked) throw new Error('denied'); return storage.get(k) ?? null; },
      setItem: (k, v) => { if (blocked) throw new Error('denied'); storage.set(k, String(v)); }
    }, setTimeout: () => 0, clearTimeout() {} };
  vm.createContext(context);
  vm.runInContext(read('web/data/data.js'), context);
  const data = context.window.__WUWA_ACHIEVEMENT_DATA__;
  assert.equal(data.summary.completed, 0);
  assert.equal(data.summary.serverRecords, 0);
  assert.equal(data.summary.officialCount, 1296);
  assert.equal(data.groups.flatMap(g => g.achievements).filter(a => a.version === '3.8').length, 26);
  assert(data.groups.flatMap(g => g.achievements).every(a => !a.completed && !a.claimed && !a.finishTime && !a.progress.current));
  vm.runInContext(read('web/app.js'), context);
  return { document, dom, storage, downloads };
}
const done = a => Number(a.document.getElementById('completedStat').textContent.replaceAll(',', ''));
function progress(a, current, target) {
  const input = a.document.getElementById('searchInput');
  input.value = '300170'; input.dispatchEvent(new a.dom.Event('input'));
  assert.equal(a.document.querySelector('.achievement-progress')?.getAttribute('aria-label'),
    `当前进度 ${current} / ${target}，还差 ${Math.max(0, target - current)}`);
}
async function importFile(a, data) {
  const input = a.document.getElementById('fileInput');
  input.files = [{ text: async () => JSON.stringify(data) }];
  input.dispatchEvent(new a.dom.Event('change'));
  await new Promise(resolve => setImmediate(resolve));
  assert(!a.document.getElementById('toast').textContent.startsWith('导入失败'));
}
async function main() {
  assert.equal(read('web/data/latest-capture.js').trim(), 'window.__WUWA_LATEST_CAPTURE__ = null;');
  assert.equal(read('web/app.js'), read('src/WuwaAchievementManager/web/app.js'));
  assert.equal(done(boot()), 0);
  let a = boot(new Map(), synthetic);
  assert.equal(done(a), 2); progress(a, 46, 50);
  assert.equal(a.document.getElementById('starsStat').textContent, '10');
  assert.equal(a.document.getElementById('claimedStat').textContent, '2');
  a.document.getElementById('exportTrackerButton').click();
  a.document.getElementById('exportMoealkyneButton').click();
  assert.deepEqual(a.downloads[0].sort((x,y) => x-y), [100101, 201541]);
  assert.equal(a.downloads[1].length, 2);
  assert(a.downloads[1].some(v => v.serial_number === 'JO 5-99'));
  console.log('neutral_catalog_and_synthetic_dual_export=pass');

  a = boot(new Map([[key, '[]']]), synthetic, 'capture-A');
  assert.equal(done(a), 2);
  a.document.querySelector('.achievement.completed .check').click();
  assert.equal(done(a), 1);
  a = boot(a.storage, synthetic, 'capture-A');
  assert.equal(done(a), 1); progress(a, 46, 50);
  assert.equal(done(boot(a.storage, synthetic, 'capture-A', '?import=latest')), 1);
  assert.equal(done(boot(new Map(), synthetic, 'capture-A', '?import=latest')), 2);
  assert.equal(done(boot(new Map(), synthetic, 'capture-A')), 2);
  assert.equal(done(boot(a.storage, synthetic, 'capture-B')), 2);
  assert.equal(done(boot(new Map([[key, '[100101]']]), synthetic)), 1);
  assert.equal(done(boot(new Map(), synthetic, 'capture-A', '', true)), 2);
  console.log('capture_identity_reload_manual_state_and_storage_denied=pass');

  a = boot(); await importFile(a, synthetic); progress(a, 46, 50);
  a = boot(a.storage); assert.equal(done(a), 2); progress(a, 46, 50);
  a.document.getElementById('exportReadableButton').click();
  const backup = a.downloads.at(-1);
  assert.equal(backup.summary.completed, 2);
  const b = boot(); await importFile(b, backup); assert.equal(done(b), 2); progress(b, 46, 50);
  await importFile(b, [100101]); assert.equal(done(b), 1); progress(b, 46, 50);
  await importFile(b, { AchievementInfoResponse: { achievement_group_info_list: [{ achievement_entry_list: [{ id: 300170, progress: { total_progress: 50 } }] }] } });
  progress(b, 0, 50);
  await importFile(b, { AchievementInfoResponse: { achievement_group_info_list: [{ achievement_entry_list: [{ id: 300170 }] }] } });
  assert.equal(b.document.querySelector('.achievement-progress'), null);
  console.log('manual_import_backup_progress_zero_and_unknown=pass');
  console.log('public_web_tests=pass');
}
main().catch(error => { console.error(error); process.exitCode = 1; });
