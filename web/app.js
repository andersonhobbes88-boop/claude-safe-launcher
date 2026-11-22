/* ══════════════════════════════════════════════════
   Claude 安全启动器 · 交互逻辑
   ══════════════════════════════════════════════════ */
'use strict';

const $ = (id) => document.getElementById(id);
const api = (path, body) => fetch(path, body ? {
  method: 'POST',
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify(body)
} : {}).then(r => r.json());

let state = {
  credVisible: false,
  running: false,
  waiting: false,
  monitoring: false,
  finished: false,
  v6Warned: false,
  doc: 'install',
  summary: null
};

let realCred = { subUrl: '', ip: '', user: '', pass: '' };

/* ───────── 主题 ───────── */
function initTheme() {
  const urlTheme = new URLSearchParams(location.search).get('theme');
  if (urlTheme === 'dark' || urlTheme === 'light') localStorage.setItem('theme', urlTheme);
  const saved = localStorage.getItem('theme') || 'light';
  document.documentElement.dataset.theme = saved;
  $('btnTheme').textContent = saved === 'dark' ? '☀' : '🌙';
}

$('btnTheme').onclick = () => {
  const cur = document.documentElement.dataset.theme;
  const next = cur === 'dark' ? 'light' : 'dark';
  document.documentElement.dataset.theme = next;
  localStorage.setItem('theme', next);
  $('btnTheme').textContent = next === 'dark' ? '☀' : '🌙';
  toast(next === 'dark' ? '已切换为深色' : '已切换为浅色');
};

/* ───────── 页签 ───────── */
document.querySelectorAll('.tab').forEach(btn => {
  btn.onclick = () => switchTab(btn.dataset.tab);
});

function switchTab(name) {
  document.querySelectorAll('.tab').forEach(b => b.classList.toggle('active', b.dataset.tab === name));
  document.querySelectorAll('.panel').forEach(p => p.classList.toggle('active', p.id === 'panel-' + name));
  if (name === 'log') refreshLog();
  if (name === 'docs' && !$('docBody').dataset.loaded) loadDoc(state.doc);
}

/* ───────── Toast ───────── */
let toastTimer;
function toast(msg) {
  const t = $('toast');
  t.textContent = msg;
  t.classList.add('show');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.remove('show'), 2200);
}

/* ───────── 状态 ───────── */
async function refreshStatus() {
  try {
    const s = await api('/api/status');
    if (!s.ok) return;

    const tun = s.tun === 'true';                 // 后端已经按"实际运行"算过了
    const clashOn = s.clashRunning !== false;

    // ── 状态卡：三种情况分清楚 ──
    if (!clashOn) {
      $('statusDot').className = 'dot off';
      $('modeText').textContent = 'Clash 未运行';
    } else if (tun) {
      $('statusDot').className = 'dot on';
      $('modeText').textContent = '全局 / TUN';
    } else {
      $('statusDot').className = 'dot daily';
      $('modeText').textContent = '日常 / 系统代理';
    }

    // ── 出口 IP：IPv6 要标出来（那是没走代理的裸连接）──
    let ipTxt = '出口 ' + (s.ip || '检测失败');
    if (!s.ip) {
      ipTxt = '出口 检测失败';
    } else if (s.ipFamily === 'ipv6') {
      ipTxt += '（IPv6 直连，未走代理）';
    } else if (!clashOn) {
      ipTxt += '（Clash 未运行，裸连接）';
    }
    $('ipText').textContent = ipTxt;

    // ── 有公网 IPv6 就提示风险（只提示一次，不刷屏）──
    if (s.hasPublicIPv6 && !state.v6Warned) {
      state.v6Warned = true;
      toast('检测到公网 IPv6：Clash 若异常退出会走 IPv6 直连暴露真实地址');
    }

    // ── 进度对账：外部把网络改回日常了，界面不能还停在半路 ──
    if (state.waiting && !tun) {
      api('/api/log/note', { msg: '状态对账：检测到网络已回到日常模式，进度重置' });
      state.waiting = false;
      state.running = false;
      state.monitoring = false;
      resetSteps();
      $('btnStart').textContent = '开 始';
      $('btnStart').disabled = false;
      $('btnCancel').disabled = false;
      hint('检测到网络已回到日常模式，进度已重置。', 'ok');
    } else if (state.monitoring && !clashOn) {
      // 监控中 Clash 挂了 → 也算异常，停止监控并提示
      state.monitoring = false;
      api('/api/log/note', { msg: '状态对账：监控中检测到 Clash 已停止' });
      hint('监控中检测到 Clash 已停止运行，请检查网络状态。', 'err');
    }

    if (s.version && $('appVersion')) {
      $('appVersion').textContent = 'Claude 安全启动器 v' + s.version;
    }

    renderSummary(s);
  } catch (e) { /* 服务未就绪 */ }
}




/* ───────── 自定义弹窗（替代系统 confirm，风格与界面一致）───────── */
function showModal(opt) {
  return new Promise(resolve => {
    const mask = $('modalMask');
    $('modalTitle').textContent = opt.title || '确认';
    $('modalBody').innerHTML = opt.body || '';
    $('modalOk').textContent = opt.okText || '确定';
    $('modalCancel').textContent = opt.cancelText || '取消';
    $('modalCancel').hidden = !!opt.hideCancel;
    mask.hidden = false;

    const done = (v) => {
      mask.hidden = true;
      $('modalOk').onclick = null;
      $('modalCancel').onclick = null;
      mask.onclick = null;
      document.removeEventListener('keydown', onKey);
      resolve(v);
    };
    const onKey = (e) => {
      if (e.key === 'Escape') done(false);
      if (e.key === 'Enter') done(true);
    };
    $('modalOk').onclick = () => done(true);
    $('modalCancel').onclick = () => done(false);
    mask.onclick = (e) => { if (e.target === mask) done(false); };
    document.addEventListener('keydown', onKey);
    setTimeout(() => { const b = $('modalOk'); if (b && !b.hidden) b.focus(); }, 30);
  });
}
const ask = showModal;

/* ───────── 运行环境检查 ───────── */
const ENV_NAMES = { python: 'Python', clash: 'Clash Verge', kernel: 'Clash 内核',
                    clashcfg: 'Clash 配置目录', claude: 'Claude Desktop' };

function renderEnv(items) {
  const list = $('envList');
  if (!list) return;
  state.env = items || [];
  const missing = state.env.filter(i => !i.ok);

  const sum = $('envSum');
  if (missing.length === 0) {
    sum.textContent = '全部就绪';
    sum.className = 'env-sum';
  } else {
    const names = missing.map(i => ENV_NAMES[i.key] || i.name).join('、');
    sum.textContent = '缺 ' + missing.length + ' 项：' + names;
    sum.className = 'env-sum bad';
  }

  list.innerHTML = state.env.map(it => {
    const dot = it.ok ? '<span class="ok-dot"></span>' : '<span class="bad-dot"></span>';
    const ops = [];
    if (!it.ok) {
      if (it.download) ops.push(`<button class="link-btn" data-env="${it.key}" data-op="dl">去下载</button>`);
      if (it.key !== 'kernel' && it.key !== 'clashcfg')
        ops.push(`<button class="link-btn" data-env="${it.key}" data-op="pick">手动指定</button>`);
    } else if (it.key !== 'kernel' && it.key !== 'clashcfg') {
      ops.push(`<button class="link-btn" data-env="${it.key}" data-op="pick">换</button>`);
    }
    // Clash 已找到时，给一个手动重启入口（改了配置不想重新导入时用）
    if (it.ok && it.key === 'clash') {
      ops.push(`<button class="link-btn" data-env="clash" data-op="restart">重启</button>`);
    }
    const tip = (!it.ok && it.tip) ? `<div class="env-tip">↳ ${esc(it.tip)}</div>` : '';
    const path = it.path
      ? `<span class="pt" title="${esc(it.path)}">${esc(shortPath(it.path))}</span>`
      : '';
    return `<li>${dot}<span class="nm">${esc(it.name)}</span>` +
           `<span class="dt ${it.ok ? '' : 'bad'}">${esc(it.detail)}</span>` +
           path + `<span class="ops">${ops.join('')}</span></li>${tip}`;
  }).join('');

  // 「开始」按钮：必需项缺失时禁用
  const btn = $('btnStart');
  if (btn && !state.running && !state.waiting) {
    btn.disabled = missing.length > 0;
    btn.title = missing.length > 0 ? ('缺少：' + missing.map(i => ENV_NAMES[i.key] || i.name).join('、')) : '';
  }

  // 运行页的告警条（只在缺失时出现，点进去到配置页看详情）
  const alert = $('envAlert');
  if (alert) {
    if (missing.length) {
      alert.hidden = false;
      $('envAlertText').textContent =
        '缺少 ' + missing.length + ' 项：' + missing.map(i => ENV_NAMES[i.key] || i.name).join('、') +
        ' —— 补齐后才能真正跑起来';
    } else {
      alert.hidden = true;
    }
  }

  const note = $('envNote');
  if (note) {
    note.textContent = missing.length
      ? '上面标红的项是跑不起来的必要条件。装好后点「重新扫描」，或手动指定程序位置 —— 指定一次就记住，以后不用再管。'
      : '已找到依赖的位置会自动记住，下次启动直接用，不再全量搜索。';
  }

  list.querySelectorAll('[data-env]').forEach(b => {
    b.onclick = async () => {
      const key = b.dataset.env, op = b.dataset.op;
      const item = state.env.find(i => i.key === key) || {};
      if (op === 'dl') { if (item.download) window.open(item.download, '_blank'); return; }
      if (op === 'restart') {
        b.disabled = true; const t0 = b.textContent; b.textContent = '重启中…';
        toast('正在重启 Clash，约 20~40 秒…');
        const r = await api('/api/clash/restart', {});
        b.disabled = false; b.textContent = t0;
        toast(r.ok ? 'Clash 已重启' : '重启失败，看日志页');
        refreshStatus();
        return;
      }
      if (op === 'pick') {
        b.disabled = true; const old = b.textContent; b.textContent = '等待选择…';
        const r = await api('/api/env/pick', { key });
        b.disabled = false; b.textContent = old;
        if (r.ok) { toast('已指定：' + r.path); renderEnv(r.items); refreshStatus(); }
        else if (r.items) { renderEnv(r.items); }
      }
    };
  });
}

function shortPath(p) {
  if (!p) return '';
  if (p.length <= 44) return p;
  const parts = p.split('\\');
  if (parts.length <= 3) return '…' + p.slice(-42);
  return parts[0] + '\\…\\' + parts.slice(-2).join('\\');
}

async function refreshEnv(rescan) {
  try {
    const r = await api(rescan ? '/api/env/rescan' : '/api/env', {});
    if (r.items) renderEnv(r.items);
    if (rescan) toast(r.items.every(i => i.ok) ? '全部就绪' : '仍有缺失项，见下方列表');
  } catch (e) { }
}

if ($('btnEnvGo')) {
  $('btnEnvGo').onclick = () => {
    switchTab('config');
    const card = $('envCard');
    if (card) card.scrollIntoView({ behavior: 'smooth', block: 'start' });
  };
}

if ($('btnEnvRescan')) {
  $('btnEnvRescan').onclick = async () => {
    $('btnEnvRescan').disabled = true;
    $('btnEnvRescan').textContent = '扫描中…';
    await refreshEnv(true);
    $('btnEnvRescan').disabled = false;
    $('btnEnvRescan').textContent = '重新扫描';
  };
}

/* ───────── Claude Desktop 定位状态 ───────── */
function claudeLine(s) {
  if (s.claudeFound) {
    const p = s.claudePath || '';
    const src = s.claudeSource || '';
    const short = p.length > 46 ? '…' + p.slice(-44) : p;
    return `<span class="ok-dot"></span>已找到 · ${esc(src)}<span class="path-hint" title="${esc(p)}">${esc(short)}</span>`;
  }
  return `<span class="bad-dot"></span><b>未找到</b> · 需要先装上，或手动指定
    <span class="mini-actions">
      <button class="link-btn" data-act="rescan">重新扫描</button>
      <button class="link-btn" data-act="pick">手动选择</button>
      <button class="link-btn" data-act="download">去下载</button>
    </span>`;
}

function bindClaudeActions() {
  document.querySelectorAll('#claudeLine [data-act]').forEach(b => {
    b.onclick = async () => {
      const act = b.dataset.act;
      if (act === 'download') {
        window.open('https://claude.ai/download', '_blank');
        return;
      }
      if (act === 'rescan') {
        b.disabled = true;
        b.textContent = '扫描中…';
        const r = await api('/api/claude/find', {});
        b.disabled = false;
        b.textContent = '重新扫描';
        if (r.found) {
          toast('已找到：' + r.source);
          refreshStatus();
        } else {
          toast('仍然没找到，试过的位置：' + (r.tried || []).join('、'));
        }
        return;
      }
      if (act === 'pick') {
        b.disabled = true;
        b.textContent = '等待选择…';
        const r = await api('/api/claude/pick', {});
        b.disabled = false;
        b.textContent = '手动选择';
        if (r.ok) {
          toast('已指定：' + r.path);
          refreshStatus();
        } else if (r.error !== '已取消') {
          toast('选择失败：' + (r.error || ''));
        }
      }
    };
  });
}

function renderSummary(s) {
  const box = $('summary');
  let conf = null;
  try { conf = s.profile ? JSON.parse(s.profile) : null; } catch (e) { }

  if (!conf || !conf.profile_name) {
    box.innerHTML = '<dt>订阅</dt><dd>读取失败（检查 Python 是否在 PATH）</dd>';
    $('subInfo').textContent = '当前：读取失败';
    return;
  }
  state.summary = conf;

  box.innerHTML = `
    <dt>订阅</dt><dd>${esc(conf.profile_name)} · ${conf.proxies} 个节点（美国 ${conf.us_nodes}）</dd>
    <dt>住宅</dt><dd>${esc(maskIp(conf.residential?.server || ''))}:${conf.residential?.port || ''} · 账号 ${mask(conf.residential?.user || '')}</dd>
    <dt>DNS</dt><dd>${esc((conf.dns_servers || []).join(', ') || '—')}</dd>
    <dt>第一跳</dt><dd>US-Relay · ${conf.relay_nodes} 个美国节点，自动故障转移</dd>
    <dt>Claude</dt><dd id="claudeLine">${claudeLine(s)}</dd>
  `;
  bindClaudeActions();
  $('subInfo').textContent = `当前：${conf.profile_name} · ${conf.proxies} 节点 · 美国 ${conf.us_nodes} · DNS ${(conf.dns_servers || []).join(', ')}`;

  // 自动填充输入框（只在空的时候填，不覆盖用户正在编辑的值）
  if (conf.residential) {
    if (!$('resiPort').value) $('resiPort').value = conf.residential.port || '443';
    if (!$('resiIp').value || !realCred.ip) {
      realCred.ip = conf.residential.server || '';
      realCred.user = conf.residential.user || '';
      realCred.pass = conf.residential.password || '';
      realCred.subUrl = conf.profile_url || '';
      paintCred();
    }
  }
  if (!$('dns').value) {
    const d = (conf.dns_servers || []).join(', ');
    $('dns').value = d || '8.8.8.8, 1.1.1.1';
  }
}

/* ───────── 脱敏 ───────── */
function mask(s) {
  s = s || '';
  if (s.length <= 6) return s.replace(/./g, '*');
  return s.slice(0, 3) + '*'.repeat(Math.max(3, s.length - 6)) + s.slice(-3);
}
function maskIp(ip) {
  if (!ip) return '';
  const p = ip.split('.');
  return p.length === 4 ? `${p[0]}.***.***.${p[3]}` : mask(ip);
}
function maskUrl(u) {
  if (!u) return '';
  const i = u.indexOf('://');
  if (i < 0) return mask(u);
  return u.slice(0, i + 6) + '********' + u.slice(-6);
}

function paintCred() {
  $('subUrl').value = state.credVisible ? realCred.subUrl : maskUrl(realCred.subUrl);
  $('resiIp').value = state.credVisible ? realCred.ip : maskIp(realCred.ip);
  $('resiUser').value = state.credVisible ? realCred.user : mask(realCred.user);
  $('resiPass').value = state.credVisible ? realCred.pass : mask(realCred.pass);
  $('subUrl').readOnly = !state.credVisible;
  $('resiIp').readOnly = !state.credVisible;
  $('resiUser').readOnly = !state.credVisible;
  $('resiPass').readOnly = !state.credVisible;
  $('btnEye').textContent = state.credVisible ? '隐' : '显';
}

$('btnEye').onclick = () => {
  if (state.credVisible) {
    // 保存用户编辑
    realCred.subUrl = $('subUrl').value.trim();
    realCred.ip = $('resiIp').value.trim();
    realCred.user = $('resiUser').value.trim();
    realCred.pass = $('resiPass').value.trim();
  }
  state.credVisible = !state.credVisible;
  paintCred();
};

/* ───────── 配置页动作 ───────── */
$('btnReload').onclick = () => { realCred = { subUrl: '', ip: '', user: '', pass: '' }; refreshStatus(); toast('已重新读取'); };

$('btnImport').onclick = async () => {
  const url = realCred.subUrl || $('subUrl').value.trim();
  if (!url) { toast('先填订阅链接'); return; }
  $('btnImport').disabled = true;
  const oldTxt = $('btnImport').textContent;
  $('btnImport').textContent = '导入中…';
  hint('正在导入订阅，完成后会自动重启 Clash 让配置生效（约 20~40 秒）…');
  try {
    const r = await api('/api/import', { url });
    if (r.ok) {
      toast(r.restarted ? '订阅已导入，Clash 已自动重启' : '订阅已导入');
      $('subInfo').textContent = '已导入，正在读取配置…';
      refreshStatus();
      refreshEnv(false);
    } else {
      toast('导入失败，详情看「日志」页');
      hint('导入失败：' + (r.error || '').slice(0, 200), 'err');
    }
  } catch (e) {
    toast('导入出错：' + e.message);
  }
  $('btnImport').disabled = false;
  $('btnImport').textContent = oldTxt;
};

$('btnProvision').onclick = async () => {
  if (!realCred.ip || !realCred.user || !realCred.pass) { toast('IP / 账号 / 密码 都要填'); return; }
  const btn = $('btnProvision');
  btn.disabled = true;
  const oldTxt = btn.textContent;
  btn.textContent = '写入中…';
  hint('正在写入配置，完成后会自动重启 Clash Verge（约 20~40 秒，不用你去点「重启内核」）…');
  try {
    const r = await api('/api/provision', {
      ip: realCred.ip,
      port: $('resiPort').value.trim() || '443',
      user: realCred.user,
      pass: realCred.pass,
      dns: $('dns').value.trim() || '8.8.8.8, 1.1.1.1'
    });
    if (r.ok) {
      toast(r.restarted ? '配置已写入，Clash 已自动重启' : '配置已写入');
      hint(r.restarted ? '配置已生效（Clash 已自动重启）。可以点「测试连通性」验证，或回「运行」页开始。' : '配置已写入。', 'ok');
      refreshStatus();
      refreshEnv(false);
    } else {
      toast('写入失败，详情看「日志」页');
      hint('写入失败：' + (r.error || '').slice(0, 200), 'err');
    }
  } catch (e) {
    toast('写入出错：' + e.message);
  }
  btn.disabled = false;
  btn.textContent = oldTxt;
};

$('btnTest').onclick = async () => {
  configMsg('正在测试住宅链路（最多 30 秒）…');
  try {
    const r = await api('/api/test-resi', {});
    if (r.ok) configMsg('住宅链路可用，出口 ' + r.ip, 'ok');
    else configMsg(r.error || '住宅链路不通', 'err');
  } catch (e) { configMsg('请求失败：' + e.message, 'err'); }
};

function configMsg(text, cls) {
  const el = $('configMsg');
  el.textContent = text;
  el.className = 'msg' + (cls ? ' ' + cls : '');
}

$('btnGoConfig').onclick = () => switchTab('config');

/* ───────── 运行流程 ───────── */
const STEPS = 5;
function setStep(idx, st) {
  const li = document.querySelector(`.stepper li[data-step="${idx}"]`);
  if (!li) return;
  li.classList.remove('run', 'done', 'fail', 'wait', 'monitoring');
  if (st === 'monitoring') {
    li.classList.add('monitoring');
    // 文字后面加跳动省略号，表示还在进行
    const sp = li.querySelector('span');
    if (sp && !sp.querySelector('.dots')) {
      sp.insertAdjacentHTML('beforeend', '<i class="dots"></i>');
    }
  } else if (st) {
    li.classList.add(st);
    const sp = li.querySelector('span');
    const d = sp && sp.querySelector('.dots');
    if (d) d.remove();
  }

  // 「等待确认」靠底块强调，不再加文字徽标

}
function resetSteps() {
  document.querySelectorAll('.stepper li').forEach(li => {
    li.className = '';
    const d = li.querySelector('.dots');
    if (d) d.remove();
  });
}
function hint(t, kind) {
  const el = $('runHint');
  el.textContent = t;
  el.className = 'hint' + (kind ? ' ' + kind : '');
}

$('btnStart').onclick = async () => {
  if (state.waiting) { confirmFlow(); return; }
  if (state.running) return;

  api('/api/log/note', { msg: '用户点「开始」：准备切换全局住宅' });
  // 开跑前先确认运行环境齐全，避免切完网络才发现缺东西
  await refreshEnv(false);
  const missing = (state.env || []).filter(i => !i.ok);
  if (missing.length) {
    const names = missing.map(i => ENV_NAMES[i.key] || i.name).join('、');
    toast('缺少运行环境：' + names + ' —— 请看「运行环境」列表');
    hint('缺少 ' + names + '，先补齐再开始（列表里有「去下载」和「手动指定」）。');
    return;
  }
  startFlow();
};

async function startFlow() {
  state.running = true;
  $('btnStart').disabled = true;
  $('btnCancel').disabled = false;
  resetSteps();

  // 1) 切全局
  setStep(1, 'run');
  hint('正在切换全局住宅模式（会弹一个最小化窗口），通常 15~40 秒…');
  try {
    const r = await api('/api/switch', {});
    if (!r.ok) {
      const switchFailed = !!(r.raw && r.raw.startsWith('FAIL'));
      setStep(1, switchFailed ? 'fail' : 'done');
      // 只有「切换成功但校验没过」才标第 2 步失败；
      // 切换本身就挂了的话，第 2 步根本没执行，保持未开始
      if (!switchFailed) setStep(2, 'fail');
      hint('切换失败，已回滚到日常模式。详见「日志」页。', 'err');
      state.running = false;
      $('btnStart').disabled = false;
      return;
    }
    setStep(1, 'done');
    setStep(2, 'done');
    refreshStatus();

    // 3) 等确认
    setStep(3, 'wait');
    state.waiting = true;
    state.running = false;
    hint('网络已就绪（出口 ' + r.ip + '）。确认要打开 Claude Desktop 吗？');
    $('btnStart').textContent = '确认打开';
    $('btnStart').disabled = false;
  } catch (e) {
    setStep(1, 'fail');
    hint('请求失败：' + e.message);
    state.running = false;
    $('btnStart').disabled = false;
  }
}

async function confirmFlow() {
  state.waiting = false;
  state.running = true;
  $('btnStart').disabled = true;
  setStep(3, 'done');
  setStep(4, 'run');
  hint('正在启动 Claude Desktop…');

  try {
    await api('/api/claude/start', {});
    // 等进程出现
    let alive = false;
    for (let i = 0; i < 30; i++) {
      await sleep(2000);
      const a = await api('/api/claude/alive');
      if (a.alive) { alive = true; break; }
    }
    if (!alive) {
      setStep(4, 'fail');
      hint('Claude 没起来，正在恢复日常…');
      await api('/api/recover', {});
      state.running = false;
      $('btnStart').disabled = false;
      return;
    }
    setStep(4, 'done');
    setStep(5, 'monitoring');
    state.monitoring = true;
    state.running = false;
    hint('启动成功 · 监控中。关掉 Claude 会自动恢复日常；点「取消」会先关 Claude 再恢复。');
    $('btnStart').textContent = '监控中…';
    $('btnStart').disabled = true;
    api('/api/log/note', { msg: '已启动 Claude，进入监控（每 2 秒检测一次进程）' });
    toast('Claude 已启动，正在监控');
    monitorLoop();
  } catch (e) {
    setStep(4, 'fail');
    hint('启动失败：' + e.message);
    state.running = false;
    $('btnStart').disabled = false;
  }
}

async function monitorLoop() {
  let goneAt = null;
  while (state.monitoring) {
    await sleep(3000);
    const a = await api('/api/claude/alive');
    if (!a.alive) {
      if (!goneAt) goneAt = Date.now();
      else if (Date.now() - goneAt >= 10000) break;
    } else goneAt = null;
  }
  if (!state.monitoring) return;      // 被取消流程接管
  state.monitoring = false;
  api('/api/log/note', { msg: '监控：检测到 Claude 已退出，开始恢复日常网络' });
  // 注意：这里还不能打勾 —— 网络还没恢复
  hint('Claude 已关闭，正在恢复日常网络…');
  let ok = false;
  try {
    const r = await api('/api/recover', {});
    ok = !!(r && r.ok);
  } catch (e) { }
  setStep(5, ok ? 'done' : 'fail');
  state.finished = true;
  refreshStatus();

  if (ok) {
    // 完成瞬间：五步全绿 + 「已完成」，下方小字说明状态
    hint('已完成 · 已恢复日常状态', 'ok');
    $('btnStart').textContent = '已 完 成';
    toast('已恢复日常网络');

    // 2.5 秒后自动回到初始状态 —— 不用重启程序就能再跑一次
    setTimeout(function () {
      if (state.monitoring || state.running || state.waiting) return;  // 用户已经点了新的流程
      resetSteps();
      state.finished = false;
      state.monitoring = false;
      $('btnStart').textContent = '开 始';
      $('btnStart').disabled = false;
      $('btnCancel').disabled = false;
      hint('已恢复日常状态 · 想再用随时点「开始」', 'ok');
      refreshStatus();
    }, 2500);
  } else {
    // 失败时保持现状，让用户看到红叉，按钮仍可点重试
    hint('恢复网络失败，请到「日志」页查看，或手动点「取消 / 恢复日常」重试。', 'err');
    $('btnStart').textContent = '恢复失败';
    $('btnStart').disabled = false;
    $('btnCancel').disabled = false;
  }
}

$('btnCancel').onclick = async () => {
  const a = await api('/api/claude/alive');

  if (a.alive) {
    // 用界面风格一致的弹窗，不用系统 confirm
    const ok = await ask({
      title: 'Claude 还在运行',
      body: '恢复日常网络前必须先关掉它，否则它后续的请求会走机场 IP，<b>存在暴露风险</b>。\n\n现在关闭 Claude 并恢复日常吗？',
      okText: '关闭并恢复',
      cancelText: '先不动'
    });
    if (!ok) return;

    hint('正在关闭 Claude…');
    api('/api/log/note', { msg: '用户点「取消」：Claude 还在运行，先关闭再恢复' });
    $('btnCancel').disabled = true;
    await api('/api/claude/stop', {});
    for (let i = 0; i < 15; i++) {
      await sleep(1000);
      const x = await api('/api/claude/alive');
      if (!x.alive) break;
    }
    const y = await api('/api/claude/alive');
    $('btnCancel').disabled = false;
    if (y.alive) {
      hint('Claude 未能完全关闭，已中止恢复（网络仍保持住宅出口）。', 'err');
      api('/api/log/note', { msg: '中止恢复：Claude 关不掉，网络保持住宅出口' });
      await ask({
        title: '无法关闭 Claude',
        body: '等了几十秒 Claude 还在运行。\n\n为了安全，这次<b>不恢复</b>日常网络 —— 出口仍然停在住宅 IP。\n\n请手动关掉 Claude 后再点「取消 / 恢复日常」。',
        okText: '知道了',
        hideCancel: true
      });
      return;
    }
  }

  state.monitoring = false;
  state.waiting = false;
  state.running = false;
  hint('正在恢复日常网络…');
  const r = await api('/api/recover', {});
  refreshStatus();
  const ok2 = !!(r && r.ok);
  if (ok2) {
    resetSteps();
    hint('已恢复日常网络。', 'ok');
    $('btnStart').textContent = '开 始';
    toast('已恢复日常网络');
  } else {
    hint('恢复网络失败，详见「日志」页。', 'err');
    toast('恢复失败，请看日志');
  }
  $('btnStart').disabled = false;
};

/* ───────── 日志 ───────── */
async function refreshLog() {
  try {
    const r = await api('/api/log');
    const el = $('logBody');
    const atBottom = el.scrollTop + el.clientHeight >= el.scrollHeight - 30;
    el.textContent = r.log || '（暂无日志）';
    if (atBottom) el.scrollTop = el.scrollHeight;
    const lp = $('logPath');
    if (lp) {
      lp.textContent = '日志文件：' + (r.file || '—');
      lp.title = (r.file || '') + '\n\n按天分文件 · 保留 7 天 · 单文件超 4MB 自动轮转';
    }
  } catch (e) { }
}
$('btnClearLog').onclick = () => { $('logBody').textContent = '（已清空显示，文件里的记录还在）'; };
$('btnRefreshLog').onclick = refreshLog;

if ($('btnDiag')) {
  $('btnDiag').onclick = async () => {
    const b = $('btnDiag');
    b.disabled = true;
    const t0 = b.textContent;
    b.textContent = '自检中…';
    toast('正在做通信自检，约 10~30 秒…');
    try {
      const r = await api('/api/diag', {});
      const items = r.items || [];
      const bad = items.filter(i => !i.ok);
      renderDiag(items, bad);
      await refreshLog();
      toast(bad.length ? ('自检完成，' + bad.length + ' 项有问题') : '自检完成，全部正常');
    } catch (e) {
      toast('自检出错：' + e.message);
    }
    b.disabled = false;
    b.textContent = t0;
  };
}

function renderDiag(items, bad) {
  const lines = items.map(i => {
    const mark = i.ok ? 'OK  ' : '!!  ';
    const extra = i.extra ? '   → ' + i.extra : '';
    return mark + i.name + '：' + i.detail + extra;
  });
  const head = bad.length
    ? ('═══ 通信自检：' + bad.length + ' 项异常 ═══' + '\n')
    : ('═══ 通信自检：全部正常 ═══' + '\n');
  $('logBody').textContent = head + lines.join('\n') + '\n\n' +
    '（完整记录已写入日志文件，点「刷新」可看历史）';
}

if ($('btnOpenLogDir')) {
  $('btnOpenLogDir').onclick = async () => {
    const r = await api('/api/log/open', {});
    if (!r.ok) toast('打开失败：' + (r.error || ''));
  };
}

if ($('btnClearLogFile')) {
  $('btnClearLogFile').onclick = async () => {
    const yes = await ask({
      title: '清空日志文件',
      body: '会删除今天和上一次轮转的日志文件。\n\n内存里当前显示的记录会保留，方便你对照。\n\n确定清空？',
      okText: '清空',
      cancelText: '不清'
    });
    if (!yes) return;
    const r = await api('/api/log/clear', {});
    if (r.ok) { toast('日志文件已清空'); refreshLog(); }
    else toast('清空失败：' + (r.error || ''));
  };
}

/* ───────── 教程 ───────── */
document.querySelectorAll('.nav-item').forEach(b => {
  b.onclick = () => loadDoc(b.dataset.doc);
});

async function loadDoc(key) {
  state.doc = key;
  document.querySelectorAll('.nav-item').forEach(b => b.classList.toggle('active', b.dataset.doc === key));
  const DOC_FILE = {
    install: 'install.md',
    usage: 'usage.md',
    win: 'win-config.md',
    mac: 'mac-config.md',
    ai: 'ai-prompt.md'
  };
  const file = DOC_FILE[key] || 'install.md';
  const body = $('docBody');
  body.innerHTML = '<p class="caption">载入中…</p>';
  try {
    const res = await fetch('docs/' + file);
    const md = await res.text();
    body.innerHTML = renderMarkdown(md);
    body.dataset.loaded = '1';
    body.scrollTop = 0;
  } catch (e) {
    body.innerHTML = '<p class="caption warn">载入失败：' + e.message + '</p>';
  }
}

$('btnCopyDoc').onclick = async () => {
  try {
    await navigator.clipboard.writeText($('docBody').innerText);
    toast('已复制整篇教程（' + $('docBody').innerText.length + ' 字）');
  } catch (e) { toast('复制失败，请手动选择'); }
};

// 日志页：复制当前全部日志内容（方便贴给 AI 排障）
if ($('btnCopyLog')) {
  $('btnCopyLog').onclick = async () => {
    const t = $('logBody').textContent || '';
    if (!t.trim()) { toast('日志是空的'); return; }
    try {
      await navigator.clipboard.writeText(t);
      toast('已复制 ' + t.split('\n').length + ' 行日志');
    } catch (e) { toast('复制失败，请手动选中'); }
  };
}

$('btnFind').onclick = () => findInDoc();
$('docSearch').onkeydown = (e) => { if (e.key === 'Enter') { findInDoc(); e.preventDefault(); } };

function findInDoc() {
  const q = $('docSearch').value.trim();
  if (!q) return;
  const body = $('docBody');
  // 清掉旧高亮
  body.querySelectorAll('mark').forEach(m => {
    const t = document.createTextNode(m.textContent);
    m.replaceWith(t);
  });
  body.normalize();
  const walker = document.createTreeWalker(body, NodeFilter.SHOW_TEXT);
  let node, first = null;
  const hits = [];
  while ((node = walker.nextNode())) {
    const i = node.nodeValue.toLowerCase().indexOf(q.toLowerCase());
    if (i >= 0) hits.push({ node, i });
  }
  if (!hits.length) { toast('找不到：' + q); return; }
  hits.forEach(h => {
    const { node, i } = h;
    const after = node.splitText(i);
    const mid = after.splitText(q.length);
    const mark = document.createElement('mark');
    mark.textContent = after.textContent;
    after.replaceWith(mark);
    if (!first) first = mark;
  });
  first.scrollIntoView({ behavior: 'smooth', block: 'center' });
  toast(`找到 ${hits.length} 处`);
}

/* ───────── 极简 Markdown 渲染 ───────── */
function renderMarkdown(md) {
  const lines = md.replace(/\r\n/g, '\n').split('\n');
  let html = '', i = 0, inCode = false, codeBuf = [], listType = null;

  const closeList = () => { if (listType) { html += `</${listType}>`; listType = null; } };

  while (i < lines.length) {
    let line = lines[i];

    if (/^\s*```/.test(line)) {
      if (inCode) { html += codeBlock(codeBuf.join('\n')); codeBuf = []; inCode = false; }
      else { closeList(); inCode = true; }
      i++; continue;
    }
    if (inCode) { codeBuf.push(line); i++; continue; }

    // 表格
    if (/^\s*\|/.test(line)) {
      closeList();
      const rows = [];
      while (i < lines.length && /^\s*\|/.test(lines[i])) { rows.push(lines[i]); i++; }
      html += renderTable(rows);
      continue;
    }

    // 引用块
    if (/^\s*>/.test(line)) {
      closeList();
      const buf = [];
      while (i < lines.length && (/^\s*>/.test(lines[i]) || lines[i].trim() === '')) {
        buf.push(lines[i].replace(/^\s*>\s?/, ''));
        i++;
      }
      html += `<blockquote>${inline(buf.join(' ').trim())}</blockquote>`;
      continue;
    }

    // 标题
    let m;
    if ((m = line.match(/^#{1,4}\s+(.*)$/))) {
      closeList();
      const lv = m[1] ? line.match(/^#+/)[0].length : 1;
      html += `<h${lv}>${inline(m[1])}</h${lv}>`;
      i++; continue;
    }

    // 分隔线
    if (/^\s*([-*_])\1{2,}\s*$/.test(line)) { closeList(); html += '<hr>'; i++; continue; }

    // 列表
    if ((m = line.match(/^\s*[-*+]\s+(.*)$/))) {
      if (listType !== 'ul') { closeList(); html += '<ul>'; listType = 'ul'; }
      html += `<li>${inline(m[1])}</li>`;
      i++; continue;
    }
    if ((m = line.match(/^\s*\d+\.\s+(.*)$/))) {
      if (listType !== 'ol') { closeList(); html += '<ol>'; listType = 'ol'; }
      html += `<li>${inline(m[1])}</li>`;
      i++; continue;
    }

    // 空行
    if (line.trim() === '') { closeList(); i++; continue; }

    // 段落
    closeList();
    html += `<p>${inline(line.trim())}</p>`;
    i++;
  }
  closeList();
  if (inCode && codeBuf.length) html += codeBlock(codeBuf.join('\n'));
  return html;
}


/* ───────── 代码块（右上角带复制按钮）───────── */
function codeBlock(text) {
  return '<div class="code-wrap"><button class="code-copy" type="button">复制</button>' +
         '<pre><code>' + esc(text) + '</code></pre></div>';
}

// 事件委托：任何代码块的复制按钮
document.addEventListener('click', async (ev) => {
  const btn = ev.target.closest && ev.target.closest('.code-copy');
  if (!btn) return;
  const wrap = btn.closest('.code-wrap');
  const code = wrap && wrap.querySelector('code');
  if (!code) return;
  try {
    await navigator.clipboard.writeText(code.textContent);
    const old = btn.textContent;
    btn.textContent = '已复制';
    btn.classList.add('done');
    setTimeout(() => { btn.textContent = old; btn.classList.remove('done'); }, 1400);
  } catch (e) {
    toast('复制失败，请手动选中');
  }
});

function renderTable(rows) {
  const parse = (r) => r.trim().replace(/^\|/, '').replace(/\|$/, '').split('|').map(c => c.trim());
  const isSep = (r) => /^\s*\|?[\s:-]+\|[\s:|-]*$/.test(r) && r.includes('-');
  let head = null, body = [];
  rows.forEach((r, idx) => {
    if (isSep(r)) return;
    const cells = parse(r);
    if (!head && idx === 0) head = cells; else body.push(cells);
  });
  if (!head) return '';
  let html = '<table><thead><tr>' + head.map(c => `<th>${inline(c)}</th>`).join('') + '</tr></thead><tbody>';
  body.forEach(r => { html += '<tr>' + r.map(c => `<td>${inline(c)}</td>`).join('') + '</tr>'; });
  return html + '</tbody></table>';
}

function inline(s) {
  return esc(s)
    .replace(/`([^`]+)`/g, '<code>$1</code>')
    .replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>')
    .replace(/\[([^\]]+)\]\(([^)]+)\)/g, '<a href="$2" target="_blank">$1</a>');
}

function esc(s) {
  return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

const sleep = (ms) => new Promise(r => setTimeout(r, ms));

/* ───────── 启动 ───────── */
initTheme();
refreshStatus();
refreshEnv(false);
(function () {
  const t = new URLSearchParams(location.search).get('tab');
  if (t && ['run', 'config', 'docs', 'log'].includes(t)) switchTab(t);
})();
setInterval(() => { if (!state.running && !state.monitoring) refreshStatus(); }, 8000);
setInterval(() => {
  if (document.getElementById('panel-log').classList.contains('active')) refreshLog();
}, 3000);
(function () {
  const d = new URLSearchParams(location.search).get('doc');
  loadDoc(['install', 'usage', 'win', 'mac', 'ai'].includes(d) ? d : 'install');
})();
