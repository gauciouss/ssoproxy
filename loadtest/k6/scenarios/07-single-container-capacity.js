import http from 'k6/http';
import exec from 'k6/execution';
import { check, fail } from 'k6';
import { Counter, Rate, Trend } from 'k6/metrics';
import { config, users } from '../lib/config.js';
import { getField, parseResponseEntity } from '../lib/client.js';

function parseDurationSeconds(input, fallbackSec) {
  if (!input) {
    return fallbackSec;
  }
  const match = String(input).trim().match(/^(\d+(?:\.\d+)?)(ms|s|m|h)?$/i);
  if (!match) {
    return fallbackSec;
  }
  const value = Number.parseFloat(match[1]);
  const unit = (match[2] || 's').toLowerCase();
  if (unit === 'ms') {
    return value / 1000;
  }
  if (unit === 'm') {
    return value * 60;
  }
  if (unit === 'h') {
    return value * 3600;
  }
  return value;
}

function parseSteps(raw) {
  const defaultSteps = [50, 100, 200, 300, 400, 500, 600, 800, 1000];
  if (!raw || String(raw).trim() === '') {
    return defaultSteps;
  }
  const parsed = String(raw)
    .split(',')
    .map((s) => Number.parseInt(s.trim(), 10))
    .filter((n) => Number.isFinite(n) && n > 0);
  if (parsed.length === 0) {
    return defaultSteps;
  }
  // 去重並由小到大排序
  const unique = Array.from(new Set(parsed));
  unique.sort((a, b) => a - b);
  return unique;
}

function extractHost(urlStr) {
  return String(urlStr || '')
    .replace(/^https?:\/\//i, '')
    .split('/')[0];
}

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

function padRight(str, len) {
  const s = String(str);
  return s.length >= len ? s : s + ' '.repeat(len - s.length);
}

function padLeft(str, len) {
  const s = String(str);
  return s.length >= len ? s : ' '.repeat(len - s.length) + s;
}

const steps = parseSteps(__ENV.STEPS);
const stepDuration = (__ENV.STEP_DURATION || '30s').trim();
const stepCooldown = (__ENV.STEP_COOLDOWN || '5s').trim();
const stepDurationSec = Math.max(1, parseDurationSeconds(stepDuration, 30));
const stepCooldownSec = Math.max(0, parseDurationSeconds(stepCooldown, 5));

const slaP95Ms = Number.parseFloat(__ENV.SLA_P95_MS || '100');
const slaMaxErrorRate = Number.parseFloat(__ENV.SLA_MAX_ERROR_RATE || '0.001');
const minAchievedRatio = Number.parseFloat(__ENV.MIN_ACHIEVED_RATIO || '0.90');

const singleTargetMode = (__ENV.SINGLE_TARGET_MODE || 'direct').trim().toLowerCase();
const singleProxyUrl = (__ENV.SINGLE_PROXY_URL || 'http://sso-poc-proxy1:8080').replace(/\/+$/, '');
const workloadMix = (__ENV.WORKLOAD_MIX || 'proxy_and_me').trim().toLowerCase();
const proxyCpus = (__ENV.PROXY_CPUS || '2.0').trim();
const proxyMem = (__ENV.PROXY_MEM || '1024m').trim();

const hostWeb1 = extractHost(config.baseUrlWeb1) || 'test1.gd.com';
const hostWeb2 = extractHost(config.baseUrlWeb2) || 'test2.gd.com';
const useDirect = singleTargetMode !== 'lb';

// 為每一個 RPS 階梯建立獨立 Scenario 與專屬 Metrics，避免跨階梯混算 P95 / RPS
const scenarios = {};
const stepMetrics = {};
let offsetSec = 0;

for (let i = 0; i < steps.length; i += 1) {
  const rps = steps[i];
  const scenarioName = `step_${rps}rps`;
  const preAllocatedVUs = config.preAllocatedVUs || Math.max(10, Math.min(400, Math.ceil(rps * 0.5)));
  const maxVUs = config.maxVUs || Math.max(preAllocatedVUs * 3, Math.min(2000, rps * 2));

  scenarios[scenarioName] = {
    executor: 'constant-arrival-rate',
    exec: 'runCapacityStep',
    startTime: `${offsetSec}s`,
    duration: stepDuration,
    rate: rps,
    timeUnit: '1s',
    preAllocatedVUs,
    maxVUs,
  };

  stepMetrics[scenarioName] = {
    rps,
    duration: new Trend(`step_duration_${rps}`, true),
    reqs: new Counter(`step_reqs_${rps}`),
    failed: new Rate(`step_failed_${rps}`),
  };

  offsetSec += stepDurationSec + stepCooldownSec;
}

export const options = {
  insecureSkipTLSVerify: config.insecureSkipTlsVerify,
  summaryTrendStats: ['avg', 'min', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
  scenarios,
  // 不設中止式 Threshold，確保完整跑完所有階梯以取得完整曲線與 Breakpoint
  thresholds: {},
};

function buildTargetUrlAndHeaders(kind, token) {
  if (kind === 'me') {
    const base = useDirect ? singleProxyUrl : config.baseUrlWeb1;
    const headers = {
      Accept: 'application/json',
      'X-Requested-With': 'XMLHttpRequest',
      Authorization: `Bearer ${token}`,
    };
    if (useDirect) {
      headers.Host = hostWeb1;
    }
    return { url: `${base}/api/auth/Me`, headers };
  }

  const isWeb2 = kind === 'web2';
  const base = useDirect ? singleProxyUrl : (isWeb2 ? config.baseUrlWeb2 : config.baseUrlWeb1);
  const headers = {
    Accept: 'text/html,application/xhtml+xml',
    Cookie: `sso_token=${token}`,
  };
  if (useDirect) {
    headers.Host = isWeb2 ? hostWeb2 : hostWeb1;
  }
  return { url: `${base}/`, headers };
}

function issueTokenAgainstTarget(username, password) {
  const base = useDirect ? singleProxyUrl : config.baseUrlWeb1;
  const headers = {
    'Content-Type': 'application/json',
    Accept: 'application/json',
  };
  if (useDirect) {
    headers.Host = hostWeb1;
  }

  const res = http.post(
    `${base}/api/auth/token`,
    JSON.stringify({ username, password }),
    { headers, tags: { phase: 'setup' } },
  );

  const entity = parseResponseEntity(res);
  if (res.status !== 200 || entity.code !== '00-000' || !entity.body) {
    return null;
  }
  const token = String(getField(entity.body, 'token') || '');
  return token ? { username, token } : null;
}

export function setup() {
  const pool = [];
  for (let i = 0; i < config.tokenPoolSize; i += 1) {
    const user = users[i % users.length];
    const item = issueTokenAgainstTarget(user.username, user.password);
    if (item) {
      pool.push(item);
    }
  }
  if (pool.length === 0) {
    fail(`Failed to pre-issue tokens against ${useDirect ? singleProxyUrl : config.baseUrlWeb1} (mode=${singleTargetMode})`);
  }
  return { tokenPool: pool };
}

function chooseRequestKind() {
  if (workloadMix === 'proxy_only') {
    return Math.random() < 0.5 ? 'web1' : 'web2';
  }
  if (workloadMix === 'me_only') {
    return 'me';
  }
  // 預設 proxy_and_me: 70% YARP 靜態站轉發 + 30% /api/auth/Me
  const roll = Math.random();
  if (roll < 0.35) {
    return 'web1';
  }
  if (roll < 0.70) {
    return 'web2';
  }
  return 'me';
}

export function runCapacityStep(data) {
  const scenarioName = exec.scenario.name;
  const bucket = stepMetrics[scenarioName];
  if (!bucket) {
    return;
  }

  const tokenItem = data.tokenPool[(__VU - 1 + __ITER) % data.tokenPool.length];
  const kind = chooseRequestKind();
  const target = buildTargetUrlAndHeaders(kind, tokenItem.token);

  const res = http.get(target.url, {
    headers: target.headers,
    redirects: 0,
    tags: {
      step: `${bucket.rps}rps`,
      endpoint: kind === 'me' ? 'auth_me' : kind,
    },
  });

  const ok = kind === 'me'
    ? check(res, {
      'Me HTTP 200': (r) => r.status === 200,
    })
    : check(res, {
      'Proxy HTTP 200': (r) => r.status === 200,
    });

  bucket.duration.add(res.timings.duration);
  bucket.reqs.add(1);
  bucket.failed.add(!ok);
}

export function teardown(data) {
  if (!data || !Array.isArray(data.tokenPool) || data.tokenPool.length === 0) {
    return;
  }
  const base = useDirect ? singleProxyUrl : config.baseUrlWeb1;
  const batchSize = 10;
  for (let i = 0; i < data.tokenPool.length; i += batchSize) {
    const slice = data.tokenPool.slice(i, i + batchSize);
    const reqs = slice.map((item) => {
      const headers = {
        Authorization: `Bearer ${item.token}`,
        Accept: 'application/json',
      };
      if (useDirect) {
        headers.Host = hostWeb1;
      }
      return [
        'POST',
        `${base}/api/auth/logout`,
        null,
        {
          headers,
          responseCallback: http.expectedStatuses(200, 401),
          tags: { phase: 'teardown' },
        },
      ];
    });
    http.batch(reqs);
  }
}

function evaluateSteps(data) {
  const metrics = data.metrics || {};
  const results = [];
  let maxSustainableStep = null;
  let breakpointStep = null;
  let hitFailure = false;

  for (let i = 0; i < steps.length; i += 1) {
    const targetRps = steps[i];
    const durMetric = metrics[`step_duration_${targetRps}`]?.values || {};
    const reqMetric = metrics[`step_reqs_${targetRps}`]?.values || {};
    const failMetric = metrics[`step_failed_${targetRps}`]?.values || {};

    const count = Number(reqMetric.count ?? 0);
    const actualRps = count / stepDurationSec;
    const avg = Number(durMetric.avg ?? 0);
    const med = Number(durMetric.med ?? 0);
    const p90 = Number(durMetric['p(90)'] ?? 0);
    const p95 = Number(durMetric['p(95)'] ?? 0);
    const p99 = Number(durMetric['p(99)'] ?? 0);
    const max = Number(durMetric.max ?? 0);
    const errorRate = Number(failMetric.rate ?? 0);

    const reasons = [];
    if (count === 0) {
      reasons.push('no-data');
    } else {
      if (p95 > slaP95Ms) {
        reasons.push(`P95 ${p95.toFixed(1)}ms > ${slaP95Ms}ms`);
      }
      if (errorRate > slaMaxErrorRate) {
        reasons.push(`Err ${(errorRate * 100).toFixed(2)}% > ${(slaMaxErrorRate * 100).toFixed(2)}%`);
      }
      if (actualRps < targetRps * minAchievedRatio) {
        reasons.push(`Throughput ${actualRps.toFixed(1)} < ${(targetRps * minAchievedRatio).toFixed(0)} req/s`);
      }
    }

    const passed = reasons.length === 0;
    const row = {
      targetRps,
      count,
      actualRps,
      avg,
      med,
      p90,
      p95,
      p99,
      max,
      errorRate,
      passed,
      reasons,
      role: 'normal',
    };

    if (!hitFailure && passed) {
      maxSustainableStep = row;
    } else if (!hitFailure && !passed) {
      breakpointStep = row;
      hitFailure = true;
    }

    results.push(row);
  }

  if (maxSustainableStep) {
    maxSustainableStep.role = 'max_sustainable';
  }
  if (breakpointStep) {
    breakpointStep.role = 'breakpoint';
  }

  return { results, maxSustainableStep, breakpointStep };
}

function buildExecutiveSummaryLine(verdict) {
  const specText = `${proxyCpus} vCPU / ${proxyMem} RAM`;
  const slaText = `P95 <= ${slaP95Ms}ms & 錯誤率 <= ${(slaMaxErrorRate * 100).toFixed(2)}%`;

  if (verdict.maxSustainableStep) {
    const m = verdict.maxSustainableStep;
    let line = `單一 ssoproxy container (${specText}) 在 ${slaText} 條件下，最大穩定消化量 = ${m.targetRps} req/s（實測 ${m.actualRps.toFixed(1)} req/s，P95=${m.p95.toFixed(2)}ms，P99=${m.p99.toFixed(2)}ms，錯誤率=${(m.errorRate * 100).toFixed(3)}%）`;
    if (verdict.breakpointStep) {
      const b = verdict.breakpointStep;
      line += `；下一階 ${b.targetRps} req/s 觸發瓶頸（${b.reasons.join('、')}）`;
    } else {
      line += '；本次階梯全數通過，尚未觸頂，建議調高 STEPS 繼續探索上限';
    }
    return line;
  }

  if (verdict.breakpointStep) {
    const b = verdict.breakpointStep;
    return `單一 ssoproxy container (${specText}) 在最低階 ${b.targetRps} req/s 即未達標（${b.reasons.join('、')}），請調低 STEPS 或檢查瓶頸`;
  }

  return `單一 ssoproxy container (${specText}) 無有效測試資料`;
}

function buildStdout(verdict, baseName) {
  const lines = [];
  lines.push('');
  lines.push('========================================================================================');
  lines.push(' Single-Container ssoproxy Capacity Report (PERF-TC-15)');
  lines.push('========================================================================================');
  lines.push(`Spec      : ${proxyCpus} vCPU / ${proxyMem} RAM | Mode: ${singleTargetMode} (${useDirect ? singleProxyUrl : config.baseUrlWeb1}) | Workload: ${workloadMix}`);
  lines.push(`Step Plan : ${steps.join(', ')} req/s (duration=${stepDuration}, cooldown=${stepCooldown})`);
  lines.push(`SLA       : P95 <= ${slaP95Ms}ms | Error <= ${(slaMaxErrorRate * 100).toFixed(2)}% | Min Achieved >= ${(minAchievedRatio * 100).toFixed(0)}%`);
  lines.push('----------------------------------------------------------------------------------------');
  lines.push(`VERDICT   : ${buildExecutiveSummaryLine(verdict)}`);
  lines.push('----------------------------------------------------------------------------------------');

  const header = [
    padLeft('Target', 7),
    padLeft('Actual', 8),
    padLeft('Avg', 8),
    padLeft('P50', 8),
    padLeft('P90', 8),
    padLeft('P95', 8),
    padLeft('P99', 8),
    padLeft('Max', 8),
    padLeft('Err%', 7),
    padRight('Status', 20),
  ].join(' | ');
  lines.push(header);
  lines.push('-'.repeat(header.length));

  for (let i = 0; i < verdict.results.length; i += 1) {
    const r = verdict.results[i];
    let status = r.passed ? 'PASS' : 'FAIL';
    if (r.role === 'max_sustainable') {
      status = 'PASS (MAX CAPACITY)';
    } else if (r.role === 'breakpoint') {
      status = 'FAIL (BREAKPOINT)';
    }

    const row = [
      padLeft(`${r.targetRps}`, 7),
      padLeft(r.actualRps.toFixed(1), 8),
      padLeft(r.avg.toFixed(1), 8),
      padLeft(r.med.toFixed(1), 8),
      padLeft(r.p90.toFixed(1), 8),
      padLeft(r.p95.toFixed(1), 8),
      padLeft(r.p99.toFixed(1), 8),
      padLeft(r.max.toFixed(1), 8),
      padLeft((r.errorRate * 100).toFixed(2), 7),
      padRight(status, 20),
    ].join(' | ');
    lines.push(row);
    if (!r.passed && r.reasons.length > 0) {
      lines.push(`   └─ Reason: ${r.reasons.join('; ')}`);
    }
  }

  lines.push('');
  lines.push('Artifacts:');
  lines.push(`  - ${baseName}-summary.json`);
  lines.push(`  - ${baseName}-report.html`);
  lines.push('');
  return `${lines.join('\n')}\n`;
}

function buildHtml(verdict) {
  const generatedAt = new Date().toISOString();
  const verdictLine = buildExecutiveSummaryLine(verdict);
  const verdictClass = verdict.maxSustainableStep ? 'verdict-ok' : 'verdict-fail';

  const maxCardValue = verdict.maxSustainableStep
    ? `${verdict.maxSustainableStep.targetRps} req/s`
    : '未達標';
  const maxCardSub = verdict.maxSustainableStep
    ? `實測 ${verdict.maxSustainableStep.actualRps.toFixed(1)} req/s / P95 ${verdict.maxSustainableStep.p95.toFixed(2)} ms`
    : '最低階即超過 SLA';

  const bpCardValue = verdict.breakpointStep
    ? `${verdict.breakpointStep.targetRps} req/s`
    : '尚未觸頂';
  const bpCardSub = verdict.breakpointStep
    ? verdict.breakpointStep.reasons.join('、')
    : '建議提高 STEPS 繼續測試';

  const tableRows = verdict.results
    .map((r) => {
      const rowClass = r.role === 'max_sustainable'
        ? 'row-max'
        : r.role === 'breakpoint'
          ? 'row-bp'
          : '';
      const badgeClass = r.passed ? 'pass' : 'fail';
      const label = r.role === 'max_sustainable'
        ? 'PASS (最大上限)'
        : r.role === 'breakpoint'
          ? 'FAIL (瓶頸點)'
          : r.passed
            ? 'PASS'
            : 'FAIL';
      const note = r.reasons.length > 0 ? r.reasons.join('；') : '符合 SLA';
      return `<tr class="${rowClass}">
        <td><strong>${r.targetRps}</strong></td>
        <td>${fmtNum(r.actualRps)}</td>
        <td>${r.count}</td>
        <td>${fmtNum(r.avg, ' ms')}</td>
        <td>${fmtNum(r.med, ' ms')}</td>
        <td>${fmtNum(r.p90, ' ms')}</td>
        <td><strong>${fmtNum(r.p95, ' ms')}</strong></td>
        <td>${fmtNum(r.p99, ' ms')}</td>
        <td>${fmtNum(r.max, ' ms')}</td>
        <td>${fmtNum(r.errorRate * 100, '%')}</td>
        <td><span class="badge ${badgeClass}">${escapeHtml(label)}</span></td>
        <td>${escapeHtml(note)}</td>
      </tr>`;
    })
    .join('\n');

  return `<!DOCTYPE html>
<html lang="zh-Hant">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>Single-Container Capacity Report - ssoproxy</title>
<style>
  body { font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; margin: 24px; background: #f6f8fa; color: #1f2328; }
  .card { background: #fff; border: 1px solid #d0d7de; border-radius: 10px; padding: 20px; margin-bottom: 16px; }
  .verdict-ok { border-left: 6px solid #1a7f37; background: #f0fff4; }
  .verdict-fail { border-left: 6px solid #cf222e; background: #fff5f5; }
  h1, h2 { margin-top: 0; }
  .kpi-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 12px; margin-top: 14px; }
  .kpi { background: #fff; border: 1px solid #d0d7de; border-radius: 8px; padding: 14px; }
  .kpi-label { font-size: 12px; color: #57606a; margin-bottom: 4px; }
  .kpi-val { font-size: 24px; font-weight: 700; }
  .kpi-sub { font-size: 12px; color: #57606a; margin-top: 4px; }
  .meta { display: flex; flex-wrap: wrap; gap: 14px; font-size: 13px; color: #57606a; margin-top: 8px; }
  table { width: 100%; border-collapse: collapse; font-size: 13px; }
  th, td { border-bottom: 1px solid #e6ebf1; text-align: left; padding: 8px 10px; white-space: nowrap; }
  th { background: #f3f6f9; }
  tr.row-max { background: #e6ffed; }
  tr.row-bp { background: #ffebe9; }
  .badge { display: inline-block; padding: 2px 8px; border-radius: 12px; font-weight: 600; font-size: 12px; }
  .pass { background: #dafbe1; color: #1a7f37; }
  .fail { background: #ffebe9; color: #cf222e; }
  .table-wrap { overflow-x: auto; }
  code { background: #f0f3f6; padding: 2px 5px; border-radius: 4px; font-size: 12px; }
</style>
</head>
<body>
  <div class="card ${verdictClass}">
    <h1>單一 ssoproxy Container 極限容量報告 (PERF-TC-15)</h1>
    <p style="font-size:15px; font-weight:600; margin:8px 0;">${escapeHtml(verdictLine)}</p>
    <div class="kpi-grid">
      <div class="kpi">
        <div class="kpi-label">最大穩定消化量 (SLA 內)</div>
        <div class="kpi-val">${escapeHtml(maxCardValue)}</div>
        <div class="kpi-sub">${escapeHtml(maxCardSub)}</div>
      </div>
      <div class="kpi">
        <div class="kpi-label">首個瓶頸階梯 (Breakpoint)</div>
        <div class="kpi-val">${escapeHtml(bpCardValue)}</div>
        <div class="kpi-sub">${escapeHtml(bpCardSub)}</div>
      </div>
      <div class="kpi">
        <div class="kpi-label">Container 資源規格</div>
        <div class="kpi-val">${escapeHtml(proxyCpus)} vCPU / ${escapeHtml(proxyMem)}</div>
        <div class="kpi-sub">Mode: ${escapeHtml(singleTargetMode)} | Workload: ${escapeHtml(workloadMix)}</div>
      </div>
      <div class="kpi">
        <div class="kpi-label">驗收門檻 (SLA)</div>
        <div class="kpi-val">P95 &le; ${escapeHtml(slaP95Ms)} ms</div>
        <div class="kpi-sub">錯誤率 &le; ${escapeHtml((slaMaxErrorRate * 100).toFixed(2))}% | 達成率 &ge; ${escapeHtml((minAchievedRatio * 100).toFixed(0))}%</div>
      </div>
    </div>
    <div class="meta">
      <div><strong>Target:</strong> <code>${escapeHtml(useDirect ? singleProxyUrl : config.baseUrlWeb1)}</code></div>
      <div><strong>Step Duration:</strong> ${escapeHtml(stepDuration)}</div>
      <div><strong>Cooldown:</strong> ${escapeHtml(stepCooldown)}</div>
      <div><strong>Generated At:</strong> ${escapeHtml(generatedAt)}</div>
    </div>
  </div>

  <div class="card">
    <h2>各 RPS 階梯逐階對照表</h2>
    <div class="table-wrap">
      <table>
        <thead>
          <tr>
            <th>Target RPS</th>
            <th>Actual RPS</th>
            <th>Requests</th>
            <th>Avg</th>
            <th>P50</th>
            <th>P90</th>
            <th>P95</th>
            <th>P99</th>
            <th>Max</th>
            <th>Error %</th>
            <th>判定</th>
            <th>說明</th>
          </tr>
        </thead>
        <tbody>
          ${tableRows}
        </tbody>
      </table>
    </div>
  </div>
</body>
</html>`;
}

export function handleSummary(data) {
  const verdict = evaluateSteps(data);
  const baseName = `${config.reportDir}/${config.reportPrefix}-07-single-container-capacity`;

  const structured = {
    spec: {
      proxyCpus,
      proxyMem,
      singleTargetMode,
      targetUrl: useDirect ? singleProxyUrl : config.baseUrlWeb1,
      workloadMix,
      steps,
      stepDuration,
      stepCooldown,
      tokenPoolSize: config.tokenPoolSize,
    },
    sla: {
      p95Ms: slaP95Ms,
      maxErrorRate: slaMaxErrorRate,
      minAchievedRatio,
    },
    verdict: {
      summary: buildExecutiveSummaryLine(verdict),
      maxSustainableRps: verdict.maxSustainableStep ? verdict.maxSustainableStep.targetRps : null,
      maxSustainableActualRps: verdict.maxSustainableStep ? verdict.maxSustainableStep.actualRps : null,
      maxSustainableP95Ms: verdict.maxSustainableStep ? verdict.maxSustainableStep.p95 : null,
      breakpointRps: verdict.breakpointStep ? verdict.breakpointStep.targetRps : null,
      breakpointReasons: verdict.breakpointStep ? verdict.breakpointStep.reasons : [],
    },
    steps: verdict.results,
    metrics: data.metrics || {},
  };

  return {
    stdout: buildStdout(verdict, baseName),
    [`${baseName}-summary.json`]: JSON.stringify(structured, null, 2),
    [`${baseName}-report.html`]: buildHtml(verdict),
  };
}
