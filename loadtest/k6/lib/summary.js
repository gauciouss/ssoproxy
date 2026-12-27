import { config } from './config.js';

function escapeHtml(input) {
  return String(input ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function fmtNum(val, suffix = '') {
  if (val === undefined || val === null || Number.isNaN(val)) {
    return '-';
  }
  return `${Number(val).toFixed(2)}${suffix}`;
}

function collectThresholds(metrics) {
  const rows = [];
  const names = Object.keys(metrics).sort();
  for (let i = 0; i < names.length; i += 1) {
    const name = names[i];
    const thresholds = metrics[name].thresholds;
    if (!thresholds) {
      continue;
    }
    const exprs = Object.keys(thresholds);
    for (let j = 0; j < exprs.length; j += 1) {
      const expr = exprs[j];
      rows.push({
        metric: name,
        expression: expr,
        ok: Boolean(thresholds[expr].ok),
      });
    }
  }
  return rows;
}

function collectChecks(group, prefix = '') {
  const list = [];
  if (!group) {
    return list;
  }
  const fullPrefix = prefix ? `${prefix} > ${group.name}` : group.name;
  if (Array.isArray(group.checks)) {
    for (let i = 0; i < group.checks.length; i += 1) {
      const c = group.checks[i];
      const total = c.passes + c.fails;
      list.push({
        name: fullPrefix ? `${fullPrefix} :: ${c.name}` : c.name,
        passes: c.passes,
        fails: c.fails,
        rate: total > 0 ? (c.passes / total) * 100 : 100,
      });
    }
  }
  if (Array.isArray(group.groups)) {
    for (let i = 0; i < group.groups.length; i += 1) {
      list.push(...collectChecks(group.groups[i], group.name || prefix));
    }
  }
  return list;
}

function buildTextSummary(scenarioName, data) {
  const metrics = data.metrics || {};
  const thresholdRows = collectThresholds(metrics);
  const failedThresholds = thresholdRows.filter((r) => !r.ok);
  const lines = [];

  lines.push('');
  lines.push(`=== SSO Proxy Load Test Summary: ${scenarioName} (profile=${config.profile}, targetRps=${config.targetRps}) ===`);

  const httpReqs = metrics.http_reqs?.values;
  if (httpReqs) {
    lines.push(`Requests : ${httpReqs.count} (${fmtNum(httpReqs.rate)} req/s)`);
  }

  const httpFailed = metrics.http_req_failed?.values;
  if (httpFailed) {
    lines.push(`Failed   : ${fmtNum(httpFailed.rate * 100, '%')} (passes=${httpFailed.passes}, fails=${httpFailed.fails})`);
  }

  const dur = metrics.http_req_duration?.values;
  if (dur) {
    lines.push(`Latency  : avg=${fmtNum(dur.avg, 'ms')} med=${fmtNum(dur.med, 'ms')} p90=${fmtNum(dur['p(90)'], 'ms')} p95=${fmtNum(dur['p(95)'], 'ms')} p99=${fmtNum(dur['p(99)'], 'ms')} max=${fmtNum(dur.max, 'ms')}`);
  }

  lines.push('');
  lines.push(`Thresholds (${thresholdRows.length - failedThresholds.length}/${thresholdRows.length} passed):`);
  for (let i = 0; i < thresholdRows.length; i += 1) {
    const row = thresholdRows[i];
    lines.push(`  [${row.ok ? 'PASS' : 'FAIL'}] ${row.metric} : ${row.expression}`);
  }

  lines.push('');
  lines.push(`Artifacts:`);
  lines.push(`  - ${config.reportDir}/${config.reportPrefix}-${scenarioName}-summary.json`);
  lines.push(`  - ${config.reportDir}/${config.reportPrefix}-${scenarioName}-report.html`);
  lines.push('');
  return `${lines.join('\n')}\n`;
}

function buildHtmlReport(scenarioName, data) {
  const metrics = data.metrics || {};
  const thresholdRows = collectThresholds(metrics);
  const checkRows = collectChecks(data.root_group);
  const allPassed = thresholdRows.every((r) => r.ok);
  const generatedAt = new Date().toISOString();

  const trendMetricRows = Object.keys(metrics)
    .filter((name) => metrics[name].type === 'trend')
    .sort()
    .map((name) => {
      const v = metrics[name].values || {};
      return `<tr>
        <td><code>${escapeHtml(name)}</code></td>
        <td>${fmtNum(v.avg, ' ms')}</td>
        <td>${fmtNum(v.med, ' ms')}</td>
        <td>${fmtNum(v['p(90)'], ' ms')}</td>
        <td>${fmtNum(v['p(95)'], ' ms')}</td>
        <td>${fmtNum(v['p(99)'], ' ms')}</td>
        <td>${fmtNum(v.max, ' ms')}</td>
      </tr>`;
    })
    .join('\n');

  const counterRateRows = Object.keys(metrics)
    .filter((name) => metrics[name].type === 'counter' || metrics[name].type === 'rate' || metrics[name].type === 'gauge')
    .sort()
    .map((name) => {
      const m = metrics[name];
      const v = m.values || {};
      const detail = m.type === 'rate'
        ? `${fmtNum((v.rate ?? 0) * 100, '%')} (passes=${v.passes ?? 0}, fails=${v.fails ?? 0})`
        : m.type === 'counter'
          ? `${v.count ?? 0} (${fmtNum(v.rate)} /s)`
          : `${fmtNum(v.value)} (min=${fmtNum(v.min)}, max=${fmtNum(v.max)})`;
      return `<tr><td><code>${escapeHtml(name)}</code></td><td>${escapeHtml(m.type)}</td><td>${escapeHtml(detail)}</td></tr>`;
    })
    .join('\n');

  const thresholdHtml = thresholdRows
    .map((r) => `<tr>
      <td><code>${escapeHtml(r.metric)}</code></td>
      <td><code>${escapeHtml(r.expression)}</code></td>
      <td><span class="badge ${r.ok ? 'pass' : 'fail'}">${r.ok ? 'PASS' : 'FAIL'}</span></td>
    </tr>`)
    .join('\n');

  const checkHtml = checkRows
    .map((c) => `<tr>
      <td>${escapeHtml(c.name)}</td>
      <td>${c.passes}</td>
      <td>${c.fails}</td>
      <td><span class="badge ${c.fails === 0 ? 'pass' : 'fail'}">${fmtNum(c.rate, '%')}</span></td>
    </tr>`)
    .join('\n');

  return `<!DOCTYPE html>
<html lang="zh-Hant">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>SSO Proxy Load Test Report - ${escapeHtml(scenarioName)}</title>
<style>
  body { font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; margin: 24px; background: #f6f8fa; color: #1f2328; }
  .card { background: #fff; border: 1px solid #d0d7de; border-radius: 8px; padding: 20px; margin-bottom: 16px; }
  h1, h2 { margin-top: 0; }
  table { width: 100%; border-collapse: collapse; font-size: 13px; }
  th, td { border-bottom: 1px solid #e6ebf1; text-align: left; padding: 8px 10px; }
  th { background: #f3f6f9; }
  code { background: #f0f3f6; padding: 2px 5px; border-radius: 4px; font-size: 12px; }
  .meta { display: flex; flex-wrap: wrap; gap: 16px; font-size: 13px; color: #57606a; }
  .badge { display: inline-block; padding: 2px 8px; border-radius: 12px; font-weight: 600; font-size: 12px; }
  .pass { background: #dafbe1; color: #1a7f37; }
  .fail { background: #ffebe9; color: #cf222e; }
</style>
</head>
<body>
  <div class="card">
    <h1>SSO Proxy 壓力測試報告：${escapeHtml(scenarioName)}
      <span class="badge ${allPassed ? 'pass' : 'fail'}">${allPassed ? 'SLA PASS' : 'SLA FAIL'}</span>
    </h1>
    <div class="meta">
      <div><strong>Profile:</strong> ${escapeHtml(config.profile)}</div>
      <div><strong>Target RPS:</strong> ${escapeHtml(config.targetRps)}</div>
      <div><strong>Target Web1:</strong> ${escapeHtml(config.baseUrlWeb1)}</div>
      <div><strong>Generated At:</strong> ${escapeHtml(generatedAt)}</div>
    </div>
  </div>

  <div class="card">
    <h2>Thresholds 驗收門檻</h2>
    <table>
      <thead><tr><th>Metric</th><th>Expression</th><th>Status</th></tr></thead>
      <tbody>${thresholdHtml || '<tr><td colspan="3">No thresholds configured</td></tr>'}</tbody>
    </table>
  </div>

  <div class="card">
    <h2>延遲分佈 (Trend Metrics)</h2>
    <table>
      <thead><tr><th>Metric</th><th>Avg</th><th>Med</th><th>P90</th><th>P95</th><th>P99</th><th>Max</th></tr></thead>
      <tbody>${trendMetricRows || '<tr><td colspan="7">No trend metrics</td></tr>'}</tbody>
    </table>
  </div>

  <div class="card">
    <h2>吞吐與計數指標 (Counters / Rates / Gauges)</h2>
    <table>
      <thead><tr><th>Metric</th><th>Type</th><th>Value</th></tr></thead>
      <tbody>${counterRateRows || '<tr><td colspan="3">No metrics</td></tr>'}</tbody>
    </table>
  </div>

  <div class="card">
    <h2>業務斷言 (Checks)</h2>
    <table>
      <thead><tr><th>Check</th><th>Passes</th><th>Fails</th><th>Pass Rate</th></tr></thead>
      <tbody>${checkHtml || '<tr><td colspan="4">No checks</td></tr>'}</tbody>
    </table>
  </div>
</body>
</html>`;
}

export function createSummaryHandler(scenarioName) {
  return function handleSummary(data) {
    const baseName = `${config.reportDir}/${config.reportPrefix}-${scenarioName}`;
    return {
      stdout: buildTextSummary(scenarioName, data),
      [`${baseName}-summary.json`]: JSON.stringify(data, null, 2),
      [`${baseName}-report.html`]: buildHtmlReport(scenarioName, data),
    };
  };
}
