/*
 * MailPolish v2.0 — 主程序：界面交互、多方向专业改写与实时检查
 *
 * 核心升级（v2.0）：
 *  - 默认针对 DeepSeek Flash（deepseek-flash）优化：改写启用轻量思考，边写边查保持极速低成本
 *  - 专业改写支持「多方向对比（3 风格）」「定向深改」「改写力度」「单版本微调」「中文直写英文」
 *  - 整封邮件支持「整体多方向改写」与「逐段保格式替换」双模式
 *  - 改写结果默认展示干净英文成品，支持一键切换「对比原文」Diff 视图
 *  - 支持浅色 / 深色 / 跟随系统主题切换，浏览器写作台内置外贸/供应链一键示例
 */
(function () {
  'use strict';

  const VERSION = '2.0.0';
  const TU = window.TextUtil;
  const AI = window.MailPolishAI;
  const HOSTS = window.MailPolishHost;
  const MANIFEST = window.MailPolishManifest;

  // 浏览器写作台示例草稿（外贸 / 供应链 / 进出口核心场景）
  const STANDALONE_SAMPLES = [
    {
      label: '催供应商船期与单证',
      scenario: 'supplier',
      subject: 'Re: PO 4500123 – Urgent Confirmation on ETD & Shipping Docs',
      body: [
        'Hi Linda,',
        '',
        'Please kindly be noted that we still did not receive the updated ETD and draft B/L for PO 4500123 (2x40ft reefer containers).',
        'Our customer DC appointment is already booked on Nov 18, so we hope you can push your factory and forwarder to confirm the vessel schedule before this Friday 5pm.',
        'If the documents come late, it will cause very big demurrage and detention fee at LA port, which we cannot accept.',
        '',
        'Please revert ASAP. Thanks for your kindly support.',
        '',
        'Best regards,',
        'Alex'
      ].join('\n'),
      context: 'From: Linda <linda@factory.example>\nSubject: PO 4500123\n\nHi Alex, production is almost finished and we are checking booking space with the forwarder. Will update you soon.'
    },
    {
      label: '通知客户船期延误',
      scenario: 'delay',
      subject: 'Update on PO 882104 – Vessel Rollover & Revised ETA',
      body: [
        'Hi Sarah,',
        '',
        'Sorry for the inconvenience caused. Due to port congestion at Qingdao, our carrier rolled PO 882104 (1,200 cases Shrimp Spring Rolls) to the next sailing.',
        'So the ETA to Long Beach will delay from Oct 20 to Oct 25. We are already talking with our drayage carrier to do priority pick up once container discharge so we can catch your DC delivery window.',
        'Please let us know if we need to reschedule the Oct 24 appointment. We will keep you posted everyday.',
        '',
        'Best regards,',
        'Alex'
      ].join('\n'),
      context: 'From: Sarah <sarah@usretailer.example>\nSubject: PO 882104 delivery\n\nHi Alex, just checking that PO 882104 is still on track for our Oct 24 DC appointment. Inventory is getting tight ahead of the promo.'
    },
    {
      label: '报价与条款谈判',
      scenario: 'pricing',
      subject: 'Re: Q4 Pricing Proposal – FOB Qingdao',
      body: [
        'Hi Mark,',
        '',
        'Thanks for your feedback on our Q4 quotation. We understand your target price is $18.20/case, however raw material cost already increased 8% this quarter and ocean freight peak season surcharge is still high.',
        'So we really cannot do $18.20 under DDP terms. The best we can offer is $18.65/case FOB Qingdao with MOQ 1x40ft FCL, or we can keep $18.80 if you want 60 days payment term.',
        'Hope we can reach a win-win agreement soon so we can lock the raw material before next Monday.',
        '',
        'Best regards,',
        'Alex'
      ].join('\n'),
      context: 'From: Mark <mark@buyer.example>\nSubject: Q4 Pricing\n\nHi Alex, your Q4 quote is higher than last quarter. Can you meet us at $18.20/case DDP LA so we can confirm the volume this week?'
    }
  ];

  // ---------------------------------------------------------------------------
  // 本机存储
  // ---------------------------------------------------------------------------
  const store = {
    prefix: 'mailpolish.',
    init(partitionKey) { this.prefix = (partitionKey ? String(partitionKey) + '|' : '') + 'mailpolish.'; },
    get(key, fallback) {
      try {
        const v = window.localStorage.getItem(this.prefix + key);
        return v == null ? fallback : JSON.parse(v);
      } catch (e) { return fallback; }
    },
    set(key, value) {
      try { window.localStorage.setItem(this.prefix + key, JSON.stringify(value)); return true; } catch (e) { return false; }
    }
  };

  let settings = Object.assign({}, AI.DEFAULT_SETTINGS);
  let host = null;
  let inOutlook = false;

  // ---------------------------------------------------------------------------
  // DOM 与小工具
  // ---------------------------------------------------------------------------
  const $ = (sel, rootEl) => (rootEl || document).querySelector(sel);

  /** 安全创建元素：动态内容一律走 textContent，绝不把 AI 输出当 HTML 注入 */
  function el(tag, props) {
    const node = document.createElement(tag);
    if (props) {
      for (const k of Object.keys(props)) {
        const v = props[k];
        if (v == null || v === false) continue;
        if (k === 'class') node.className = v;
        else if (k === 'text') node.textContent = v;
        else if (k === 'style') node.setAttribute('style', String(v));
        else if (k.slice(0, 2) === 'on' && typeof v === 'function') node.addEventListener(k.slice(2), v);
        else node.setAttribute(k, v === true ? '' : String(v));
      }
    }
    for (let i = 2; i < arguments.length; i++) append(node, arguments[i]);
    return node;
  }
  function append(node, child) {
    if (child == null || child === false) return;
    if (Array.isArray(child)) { child.forEach(c => append(node, c)); return; }
    node.appendChild(child instanceof Node ? child : document.createTextNode(String(child)));
  }
  function clear(node) { while (node && node.firstChild) node.removeChild(node.firstChild); }

  function btn(label, kind, onclick, disabled) {
    return el('button', { type: 'button', class: 'btn small' + (kind ? ' ' + kind : ''), onclick, disabled: disabled ? true : null }, label);
  }

  function diffNodes(a, b) {
    return TU.wordDiff(a, b).map(op => (op.op === 'eq' ? op.text : el(op.op === 'del' ? 'del' : 'ins', {}, op.text)));
  }

  let toastTimer = null;
  function toast(msg, ms) {
    const t = $('#toast');
    t.textContent = msg;
    t.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { t.hidden = true; }, ms || 3500);
  }

  async function copyText(text) {
    try {
      if (navigator.clipboard && window.isSecureContext) { await navigator.clipboard.writeText(text); return true; }
    } catch (e) { /* 降级 */ }
    try {
      const ta = el('textarea', { style: 'position:fixed;left:-9999px;top:0' });
      ta.value = text;
      document.body.appendChild(ta);
      ta.select();
      const ok = document.execCommand('copy');
      ta.remove();
      return ok;
    } catch (e) { return false; }
  }
  async function copyWithToast(text, okMsg) {
    toast((await copyText(text)) ? (okMsg || '已复制到剪贴板') : '复制失败，请手动选中复制');
  }

  function setBusy(button, busyText) {
    const origNodes = Array.from(button.childNodes);
    button.disabled = true;
    clear(button);
    append(button, [el('span', { class: 'spinner' }), el('span', {}, busyText)]);
    return () => {
      button.disabled = false;
      clear(button);
      origNodes.forEach(n => button.appendChild(n));
    };
  }

  function errText(e) { return e && e.message ? e.message : String(e); }
  function toLF(s) { return String(s || '').replace(/\r\n?|[\v\u2028\u2029]/g, '\n'); }

  // ---------------------------------------------------------------------------
  // 主题管理（浅色 / 深色 / 跟随系统）
  // ---------------------------------------------------------------------------
  function applyTheme() {
    const t = settings.theme;
    if (t === 'light' || t === 'dark') document.documentElement.dataset.theme = t;
    else delete document.documentElement.dataset.theme;
    const labelMap = { auto: '外观：跟随系统（点击切换）', light: '外观：浅色模式（点击切换）', dark: '外观：深色模式（点击切换）' };
    const b = $('#btnTheme');
    if (b) b.title = labelMap[t] || labelMap.auto;
  }

  function cycleTheme() {
    const order = ['auto', 'light', 'dark'];
    const cur = order.indexOf(settings.theme);
    settings.theme = order[(cur + 1) % order.length];
    saveSettings();
    applyTheme();
    const sel = $('#themeSelect');
    if (sel) sel.value = settings.theme;
    const names = { auto: '跟随系统', light: '浅色模式', dark: '深色模式' };
    toast('已切换外观：' + names[settings.theme], 2200);
  }

  // ---------------------------------------------------------------------------
  // 顶部模型标签（突出 DeepSeek Flash 状态）
  // ---------------------------------------------------------------------------
  function renderModelBadge() {
    const badge = $('#modelBadge');
    if (!badge) return;
    const isFlash = settings.model === 'deepseek-flash';
    if (isFlash) {
      badge.textContent = settings.rewriteThinking !== false ? 'Flash · 轻思考' : 'Flash · 极速';
      badge.classList.remove('is-nonflash');
      badge.title = '当前模型：deepseek-flash（点击查看或调整设置）';
    } else {
      badge.textContent = settings.model || '未设置';
      badge.classList.add('is-nonflash');
      badge.title = '当前未使用推荐的 deepseek-flash，点击去设置切换';
    }
  }

  // ---------------------------------------------------------------------------
  // 用量与费用（估算）
  // ---------------------------------------------------------------------------
  function pad(n) { return String(n).padStart(2, '0'); }
  function localDay() { const d = new Date(); return d.getFullYear() + '-' + pad(d.getMonth() + 1) + '-' + pad(d.getDate()); }

  function loadUsage() {
    const day = localDay();
    const month = day.slice(0, 7);
    const saved = store.get('usage', {});
    const u = Object.assign({ day, calls: 0, cost: 0, month, monthCalls: 0, monthCost: 0 }, saved && typeof saved === 'object' ? saved : {});
    if (u.day !== day) { u.day = day; u.calls = 0; u.cost = 0; }
    if (u.month !== month) { u.month = month; u.monthCalls = 0; u.monthCost = 0; }
    return u;
  }
  function recordUsage(info) {
    const u = loadUsage();
    const c = Number(info && info.cost) || 0;
    u.calls += 1; u.cost += c; u.monthCalls += 1; u.monthCost += c;
    store.set('usage', u);
    renderUsage();
  }
  function fmtUSD(x) { return x < 0.01 ? '$' + x.toFixed(4) : '$' + x.toFixed(2); }
  function renderUsage() {
    const u = loadUsage();
    const offPeak = !AI.isPeak();
    $('#usage').textContent = '今日 ' + u.calls + ' 次 · 约 ' + fmtUSD(u.cost) + (offPeak ? ' · 半价时段' : '');
    $('#usageDetail').textContent = '用量估算：今日 ' + u.calls + ' 次 ≈ ' + fmtUSD(u.cost) + '；本月 ' + u.monthCalls + ' 次 ≈ ' + fmtUSD(u.monthCost) +
      '（按 DeepSeek 官方阶梯与半价时段估算，实际以账单为准）。';
  }

  async function callAI(opts) {
    const u = loadUsage();
    const cap = Number(settings.dailyCap) || AI.DEFAULT_SETTINGS.dailyCap;
    if (u.calls >= cap) throw AI.makeError('cap');
    return AI.chatJSON(Object.assign({}, opts, { settings, onUsage: recordUsage }));
  }

  // ---------------------------------------------------------------------------
  // 设置
  // ---------------------------------------------------------------------------
  function loadSettings() {
    const saved = store.get('settings', {});
    settings = Object.assign({}, AI.DEFAULT_SETTINGS, saved && typeof saved === 'object' ? saved : {});
    if (settings.replaceMode !== 'confirm') settings.replaceMode = 'direct';
    if (typeof settings.rewriteThinking !== 'boolean') settings.rewriteThinking = true;
    if (['auto', 'light', 'dark'].indexOf(settings.theme) < 0) settings.theme = 'auto';
  }
  function saveSettings() { store.set('settings', settings); }

  function updateFlashResetVisibility() {
    const btnReset = $('#btnUseFlash');
    if (!btnReset) return;
    const isFlash = !$('#customModel').value.trim() && $('#model').value === 'deepseek-flash';
    btnReset.hidden = isFlash;
  }

  function fillSettingsForm() {
    const modelSel = $('#model');
    clear(modelSel);
    AI.MODELS.forEach(m => modelSel.appendChild(el('option', { value: m.id }, m.label)));
    const known = AI.MODELS.some(m => m.id === settings.model);
    modelSel.value = known ? settings.model : AI.MODELS[0].id;
    $('#customModel').value = known ? '' : (settings.model || '');
    $('#apiKey').value = settings.apiKey || '';
    $('#apiKey').type = 'password';
    $('#btnShowKey').textContent = '显示';
    $('#rewriteThinking').checked = settings.rewriteThinking !== false;
    $('#variant').value = settings.variant === 'UK' ? 'UK' : 'US';
    $('#themeSelect').value = settings.theme || 'auto';
    $('#replaceMode').value = settings.replaceMode === 'confirm' ? 'confirm' : 'direct';
    $('#about').value = settings.about || '';
    $('#terms').value = settings.terms || '';
    $('#pauseMs').value = String(settings.pauseMs || 2000);
    if (!$('#pauseMs').value) $('#pauseMs').value = '2000';
    $('#dailyCap').value = String(settings.dailyCap || AI.DEFAULT_SETTINGS.dailyCap);
    $('#baseUrl').value = settings.baseUrl || AI.DEFAULT_SETTINGS.baseUrl;
    $('#testResult').textContent = '';
    $('#versionInfo').textContent = 'MailPolish v' + VERSION + ' · DeepSeek Flash 优化版';
    updateFlashResetVisibility();
  }

  function readSettingsForm() {
    const baseUrl = $('#baseUrl').value.trim() || AI.DEFAULT_SETTINGS.baseUrl;
    if (!/^https:\/\/[^\s/]+/i.test(baseUrl)) return { error: 'API 地址必须以 https:// 开头。' };
    let cap = parseInt($('#dailyCap').value, 10);
    if (!Number.isFinite(cap) || cap < 10) cap = 10;
    if (cap > 10000) cap = 10000;
    const theme = $('#themeSelect').value;
    return {
      value: {
        apiKey: $('#apiKey').value.trim(),
        model: $('#customModel').value.trim() || $('#model').value,
        rewriteThinking: !!$('#rewriteThinking').checked,
        variant: $('#variant').value === 'UK' ? 'UK' : 'US',
        theme: ['auto', 'light', 'dark'].indexOf(theme) >= 0 ? theme : 'auto',
        replaceMode: $('#replaceMode').value === 'confirm' ? 'confirm' : 'direct',
        about: $('#about').value.trim(),
        terms: $('#terms').value.trim(),
        pauseMs: parseInt($('#pauseMs').value, 10) || 2000,
        dailyCap: cap,
        baseUrl
      }
    };
  }

  function openSettings() {
    fillSettingsForm();
    renderUsage();
    $('#mainView').hidden = true;
    $('#settingsView').hidden = false;
  }
  function closeSettings() {
    $('#settingsView').hidden = true;
    $('#mainView').hidden = false;
  }
  function onSaveSettings() {
    const r = readSettingsForm();
    if (r.error) { toast(r.error, 5000); return; }
    Object.assign(settings, r.value);
    saveSettings();
    applyTheme();
    renderModelBadge();
    toast('设置已保存');
    if (settings.apiKey) hideNotice(); else showSetupNotice();
    closeSettings();
    retryErrors(true);
    applyLiveToggle();
  }
  function switchToFlashNow() {
    settings.model = 'deepseek-flash';
    settings.baseUrl = AI.DEFAULT_SETTINGS.baseUrl;
    settings.rewriteThinking = true;
    saveSettings();
    renderModelBadge();
    fillSettingsForm();
    hideNotice();
    toast('已切换为 DeepSeek Flash（改写轻度思考模式）', 4000);
  }
  async function onTestConnection() {
    const r = readSettingsForm();
    const out = $('#testResult');
    if (r.error) { out.textContent = '✗ ' + r.error; return; }
    if (!r.value.apiKey) { out.textContent = '✗ 请先填写 API Key'; return; }
    out.textContent = '测试中…';
    try {
      const res = await AI.testConnection(Object.assign({}, settings, r.value));
      recordUsage({ cost: res.cost });
      out.textContent = '✓ 连接成功（' + r.value.model + '）';
    } catch (e) {
      out.textContent = '✗ ' + AI.describeError(e);
    }
  }
  function onClearKey() {
    settings.apiKey = '';
    saveSettings();
    $('#apiKey').value = '';
    toast('已清除本机保存的 API Key');
    showSetupNotice();
  }

  // ---------------------------------------------------------------------------
  // 顶部提示条
  // ---------------------------------------------------------------------------
  let noticeAskFinish = null;
  function showNotice(message, actions) {
    if (noticeAskFinish) { const f = noticeAskFinish; noticeAskFinish = null; f(-1); }
    const n = $('#notice');
    clear(n);
    n.appendChild(el('div', {}, message));
    if (actions && actions.length) {
      n.appendChild(el('div', { class: 'actions' },
        actions.map(([label, fn], i) => el('button', { type: 'button', class: 'btn small' + (i === 0 ? ' primary' : ''), onclick: fn }, label))));
    }
    n.hidden = false;
  }
  function hideNotice() {
    if (noticeAskFinish) { const f = noticeAskFinish; noticeAskFinish = null; f(-1); return; }
    $('#notice').hidden = true;
  }
  function showSetupNotice() {
    showNotice('还没有填写 DeepSeek API Key。填好后即可使用 DeepSeek Flash 进行多方向专业改写与实时检查。', [['去填写 Key', openSettings]]);
  }
  function maybeShowFlashUpgradeNotice() {
    if (!settings.apiKey) { showSetupNotice(); return; }
    if (settings.model !== 'deepseek-flash' && !store.get('flashPromptDismissed', false)) {
      showNotice(
        '当前使用的是 ' + settings.model + '。v2.0 已针对 DeepSeek Flash（deepseek-flash）专项优化，支持更快的响应和更鲜明的多方向专业改写。',
        [
          ['一键切换为 Flash', switchToFlashNow],
          ['保持当前模型', () => { store.set('flashPromptDismissed', true); hideNotice(); }]
        ]
      );
    }
  }

  const pendingAsks = new Set();
  function cancelPendingAsks() { Array.from(pendingAsks).forEach(fn => fn(-1)); }
  function askVia(show, hide) {
    return (message, labels) => new Promise(resolve => {
      const finish = i => { pendingAsks.delete(finish); hide(); resolve(i); };
      pendingAsks.add(finish);
      show(message, labels, finish);
    });
  }
  const askInNotice = askVia(
    (message, labels, finish) => { showNotice(message, labels.map((label, i) => [label, () => finish(i)])); noticeAskFinish = finish; },
    () => { noticeAskFinish = null; hideNotice(); });

  function abandonPendingWrites() {
    if (pendingAsks.size) { cancelPendingAsks(); return true; }
    if (writeLock) { toast('正在写回邮件，请稍等一下再试'); return false; }
    return true;
  }

  // ---------------------------------------------------------------------------
  // 写入锁与替换策略
  // ---------------------------------------------------------------------------
  let writeLock = false;
  let itemSeq = 0;
  function beginWrite() {
    if (writeLock) { toast('上一个替换还没完成，请稍等一下'); return false; }
    writeLock = true;
    return true;
  }
  function endWrite() { writeLock = false; }

  const IMAGE_CONFIRM_TEXT = '这封邮件里有图片（如签名或来信里的 logo）。直接替换需要写回整个正文，写回后我会自动核对图片数量，如有缺失立即恢复原样。也可以先在邮件里选中该句再点替换。';
  const IMAGE_CONFIRM_MANY = '这封邮件里有图片（如签名或来信里的 logo）。批量替换需要写回整个正文，写回后会自动核对图片数量，如有缺失立即恢复原样。';
  const PER_ITEM_REASONS = new Set(['not_found', 'multiple', 'crosses_paragraph', 'empty']);

  function reasonText(reason, action) {
    const verb = action === 'undo' ? '撤销' : '替换';
    return ({
      not_found: '在正文里没找到这句（可能刚刚手动改过）。请先在邮件里选中它，再点「' + verb + '」。',
      multiple: '这句话在正文里出现了不止一次。请先在邮件里选中要改的那一处，再点「' + verb + '」。',
      crosses_paragraph: '这段文字跨了段落，没法自动精确定位。请先在邮件里选中它再点「' + verb + '」，或直接点击「复制」。',
      holistic_outlook_safe: '这封邮件包含签名、图片或历史引用，为避免破坏 Outlook 排版，请点击「复制」粘贴，或先选中你写的正文再点「替换」；需要原地保格式自动替换请切到「逐段保格式」模式。',
      empty: '没有可' + verb + '的内容。',
      has_images: '请先在邮件里选中这句话，再点「' + verb + '」。',
      image_lost: '写回后检测到图片变少，已自动恢复原样。请先选中文字再' + verb + '。',
      text_lost: '写回后检测到正文不完整，已自动恢复原样。请先选中文字再' + verb + '。',
      changed_facts: '这条建议改动了数字、日期或术语，批量替换时已跳过，请核对后在卡片上单独替换。',
      suspicious: '这段改写与原文差异较大，批量替换时已跳过，请核对后在卡片上单独替换。',
      item_changed: '你切换到了另一封邮件，这次没有' + verb + '。'
    })[reason] || verb + '没有成功。';
  }

  async function replaceWithPolicy(from, to, ask, ctx) {
    const direct = settings.replaceMode !== 'confirm';
    let r = await host.replaceSentence(from, to, { allowFullBody: direct, ctx });
    if (!r.ok && r.reason === 'has_images') {
      const choice = await ask(IMAGE_CONFIRM_TEXT, ['直接替换', '我先去选中']);
      if (choice !== 0) return { ok: false, cancelled: true };
      r = await host.replaceSentence(from, to, { allowFullBody: true, ctx });
    }
    return r;
  }

  async function revertWithPolicy(entry, ask) {
    const direct = settings.replaceMode !== 'confirm';
    let r = await host.revertEntry(entry, { allowFullBody: direct });
    if (!r.ok && r.reason === 'has_images') {
      const choice = await ask(IMAGE_CONFIRM_TEXT, ['直接撤销', '我先去选中']);
      if (choice !== 0) return { ok: false, cancelled: true };
      r = await host.revertEntry(entry, { allowFullBody: true });
    }
    return r;
  }

  async function replaceManyWithPolicy(pairs, ask, record, okLabel) {
    const direct = settings.replaceMode !== 'confirm';
    let r = await host.replaceMany(pairs, { allowFullBody: direct, record });
    if (!r.ok && r.reason === 'has_images') {
      const choice = await ask(IMAGE_CONFIRM_MANY, [okLabel, '取消']);
      if (choice !== 0) return { ok: false, cancelled: true };
      r = await host.replaceMany(pairs, { allowFullBody: true, record });
    }
    return r;
  }

  function markApplied(text) {
    TU.segmentSentences(text).forEach(s => {
      const k = TU.sentenceKey(s.text);
      live.cache.set(k, { status: 'applied', result: null, text: s.text, at: Date.now(), source: 'live' });
      live.present.add(k);
    });
  }
  function markPresent(text) {
    TU.segmentSentences(text).forEach(s => live.present.add(TU.sentenceKey(s.text)));
  }
  function isPresent(text) {
    const segs = TU.segmentSentences(text);
    return segs.length > 0 && segs.every(s => live.present.has(TU.sentenceKey(s.text)));
  }

  // ---------------------------------------------------------------------------
  // 建议卡片与状态管理
  // ---------------------------------------------------------------------------
  const cards = new Map();
  const liveCardByKey = new Map();
  let fullCardIds = [];
  let rewriteCardId = null;
  let cardSeq = 0;

  const groups = {
    full: { busy: false, confirm: null },
    rwb: { busy: false, confirm: null }
  };
  function groupOf(card) {
    if (card.source === 'full') return groups.full;
    if (card.source === 'rewriteBlock') return groups.rwb;
    return null;
  }
  function groupBusy(card) { const g = groupOf(card); return !!(g && g.busy); }

  function newCard(source, original, extra) {
    const card = Object.assign({
      id: 'c' + (++cardSeq), source, key: TU.sentenceKey(original), original, result: null,
      status: 'open', current: original, history: [], alts: null, altsSeen: [], altsRound: 0,
      altsLoading: false, altsError: '', busy: false, confirm: null, paragraph: '', at: Date.now(),
      ctx: null, failNote: '', showDiff: source !== 'rewriteBlock', diffShown: {}, refiningIdx: -1
    }, extra || {});
    cards.set(card.id, card);
    return card;
  }

  function upsertLiveCard(text, result, paragraph) {
    const key = TU.sentenceKey(text);
    const existing = cards.get(liveCardByKey.get(key));
    if (existing) {
      if (existing.status === 'open') { existing.result = result; existing.at = Date.now(); }
      return existing;
    }
    const card = newCard('live', text, { result, paragraph: paragraph || '' });
    liveCardByKey.set(key, card.id);
    return card;
  }

  function rerender() {
    renderLive();
    renderFullCards();
    renderRewrite();
  }

  function askInCard(card) {
    return askVia((message, labels, finish) => { card.confirm = { message, labels, resolve: finish }; rerender(); },
      () => { card.confirm = null; rerender(); });
  }
  function askInGroup(g) {
    return askVia((message, labels, finish) => { g.confirm = { message, labels, resolve: finish }; rerender(); },
      () => { g.confirm = null; rerender(); });
  }

  function afterApplied(card, from, to, entry, ctx) {
    if (entry) entry.cardId = card.id;
    card.history.push({ from, to, entry });
    card.current = to;
    card.ctx = ctx || null;
    card.status = 'applied';
    card.failNote = '';
    card.at = Date.now();
    markApplied(to);
    const orig = live.cache.get(card.key);
    if (orig && orig.status !== 'applied') orig.status = 'replaced';
  }

  async function applyCard(card, newText) {
    if (card.busy || groupBusy(card)) return;
    const from = card.current;
    if (TU.normalize(from) === TU.normalize(newText)) { toast('邮件里已经是这个写法了'); return; }
    if (!beginWrite()) return;
    card.busy = true;
    card.failNote = '';
    rerender();
    try {
      const r = await replaceWithPolicy(from, newText, askInCard(card), card.ctx);
      if (r.cancelled) return;
      if (!r.ok) { toast(reasonText(r.reason), 8000); return; }
      afterApplied(card, from, newText, r.entry, r.ctx);
      if (card.source !== 'live') rebaseLive();
      updateUndo();
      toast(r.method === 'body' && inOutlook ? '已替换（Outlook 光标可能会跳回开头）' : '已替换');
    } catch (e) {
      toast('替换失败：' + errText(e), 8000);
    } finally {
      endWrite();
      card.busy = false;
      rerender();
    }
  }

  async function undoCard(card) {
    const last = card.history[card.history.length - 1];
    if (!last || card.busy || groupBusy(card)) return;
    if (!beginWrite()) return;
    card.busy = true;
    rerender();
    try {
      const entry = last.entry || { original: last.from, replacement: last.to, method: 'body' };
      if (entry.method !== 'whole_html' && entry.method !== 'whole') entry.ctx = card.ctx;
      const r = await revertWithPolicy(entry, askInCard(card));
      if (r.cancelled) return;
      if (!r.ok) { toast(reasonText(r.reason, 'undo'), 8000); return; }
      card.history.pop();
      card.current = last.from;
      card.ctx = r.ctx || null;
      card.status = card.history.length ? 'applied' : 'open';
      card.at = Date.now();
      markPresent(last.from);
      if (!card.history.length) {
        const orig = live.cache.get(card.key);
        if (orig) orig.status = card.result ? 'issues' : 'ok';
      }
      if (card.source !== 'live') rebaseLive();
      updateUndo();
      toast('已撤销');
    } catch (e) {
      toast('撤销失败：' + errText(e), 8000);
    } finally {
      endWrite();
      card.busy = false;
      rerender();
    }
  }

  function ignoreCard(card) {
    card.status = 'ignored';
    const orig = live.cache.get(card.key);
    if (orig && orig.status === 'issues') orig.status = 'ignored';
    rerender();
  }

  function dismissCard(card) {
    card.status = 'dismissed';
    rerender();
  }

  // ---------------------------------------------------------------------------
  // 批量替换 / 撤销
  // ---------------------------------------------------------------------------
  let batchSeq = 0;
  function pickCorrected(card) { return card.result && card.result.changed ? card.result.corrected : ''; }
  function pickBetter(card) { return card.result ? (card.result.better || pickCorrected(card)) : ''; }

  function isSuspicious(card, to) {
    return !!(card.result && card.result.reviewOnly && to === card.result.corrected);
  }
  function batchKind(card, pick, terms) {
    if (card.status !== 'open') return '';
    const to = pick(card);
    if (!to || TU.normalize(to) === TU.normalize(card.current)) return '';
    if (isSuspicious(card, to)) return 'review';
    return TU.invariantWarnings(card.current, to, terms).length ? 'review' : 'ok';
  }
  function countKind(list, pick, kind) {
    const terms = TU.parseTerms(settings.terms);
    return list.filter(c => batchKind(c, pick, terms) === kind).length;
  }

  async function applyGroup(g, list, pick, unit) {
    const u = unit || '处';
    if (g.busy) return;
    const terms = TU.parseTerms(settings.terms);
    const items = [];
    const skipped = [];
    list.forEach(card => {
      if (card.busy) return;
      const kind = batchKind(card, pick, terms);
      if (kind === 'review') skipped.push(card);
      else if (kind === 'ok') items.push({ card, to: pick(card) });
    });
    skipped.forEach(card => { card.failNote = reasonText(isSuspicious(card, pick(card)) ? 'suspicious' : 'changed_facts'); });
    if (!items.length) {
      toast(skipped.length ? '有 ' + skipped.length + ' ' + u + '需要你核对，请在卡片上单独替换。' : '没有需要替换的内容', 6000);
      rerender();
      return;
    }
    if (!beginWrite()) return;
    g.busy = true;
    items.forEach(it => { it.card.busy = true; it.card.failNote = ''; });
    rerender();
    try {
      const pairs = items.map(it => ({ original: it.card.current, replacement: it.to, ctx: it.card.ctx }));
      const r = await replaceManyWithPolicy(pairs, askInGroup(g), true, '全部替换');
      if (r.cancelled) return;
      if (!r.results) { toast(reasonText(r.reason), 8000); return; }
      const batchId = 'b' + (++batchSeq);
      let okN = 0;
      r.results.forEach((res, i) => {
        const it = items[i];
        if (res.ok) {
          okN++;
          if (res.entry) res.entry.batchId = batchId;
          afterApplied(it.card, it.card.current, it.to, res.entry, res.ctx);
        } else if (PER_ITEM_REASONS.has(res.reason)) {
          it.card.failNote = reasonText(res.reason);
        }
      });
      if (okN) { rebaseLive(); updateUndo(); }
      const notDone = items.length - okN + skipped.length;
      if (!okN) toast(PER_ITEM_REASONS.has(r.reason) ? '没能自动替换，原因写在卡片上。' : reasonText(r.reason), 8000);
      else if (notDone) toast('已替换 ' + okN + ' ' + u + '；另有 ' + notDone + ' ' + u + '需手动核对。', 7000);
      else toast('已全部替换（' + okN + ' ' + u + '），不满意可点「撤销全部」。', 5000);
    } catch (e) {
      toast('替换失败：' + errText(e), 8000);
    } finally {
      endWrite();
      g.busy = false;
      items.forEach(it => { it.card.busy = false; });
      rerender();
    }
  }

  async function revertCards(g, list, toOriginal, unit) {
    const u = unit || '处';
    if (g.busy) return;
    const items = list.filter(c => c.status === 'applied' && c.history.length && !c.busy);
    if (!items.length) { toast('没有可撤销的替换'); return; }
    if (!beginWrite()) return;
    g.busy = true;
    items.forEach(c => { c.busy = true; });
    rerender();
    try {
      const targets = items.map(c => (toOriginal ? c.history[0] : c.history[c.history.length - 1]).from);
      const pairs = items.map((c, i) => ({ original: c.current, replacement: targets[i], ctx: c.ctx }));
      const r = await replaceManyWithPolicy(pairs, askInGroup(g), false, '全部撤销');
      if (r.cancelled) return;
      if (!r.results) { toast(reasonText(r.reason, 'undo'), 8000); return; }
      let okN = 0;
      r.results.forEach((res, i) => {
        if (!res.ok) return;
        okN++;
        const c = items[i];
        const removed = toOriginal ? c.history.splice(0) : [c.history.pop()];
        removed.forEach(h => { if (h.entry) host.removeUndo(h.entry); });
        c.current = targets[i];
        c.ctx = res.ctx || null;
        c.status = c.history.length ? 'applied' : 'open';
        c.at = Date.now();
        markPresent(targets[i]);
        if (!c.history.length) {
          const orig = live.cache.get(c.key);
          if (orig) orig.status = c.result ? 'issues' : 'ok';
        }
      });
      if (okN) { rebaseLive(); updateUndo(); }
      const failN = items.length - okN;
      if (!okN) toast(reasonText(r.reason, 'undo'), 8000);
      else if (failN) toast('已撤销 ' + okN + ' ' + u + '；另有 ' + failN + ' ' + u + '未找到，可在卡片上单独处理。', 7000);
      else toast('已撤销 ' + okN + ' ' + u, 4000);
    } catch (e) {
      toast('撤销失败：' + errText(e), 8000);
    } finally {
      endWrite();
      g.busy = false;
      items.forEach(c => { c.busy = false; });
      rerender();
    }
  }

  function renderGroupBar(box, g, buttons, info, extraDisabled) {
    const disabled = g.busy || !!extraDisabled;
    const sig = [buttons.map(b => b[0] + '|' + b[1]).join('\u0003'), disabled ? 1 : 0, g.busy ? 1 : 0,
      g.confirm ? g.confirm.message : '', info || ''].join('\u0001');
    if (box.dataset.sig === sig) return;
    box.dataset.sig = sig;
    clear(box);
    if (info) box.appendChild(el('div', { class: 'muted small' }, info));
    if (buttons.length) {
      box.appendChild(el('div', { class: 'actions' },
        buttons.map(([label, kind, fn]) => btn(label, kind, fn, disabled)),
        g.busy ? el('span', { class: 'muted small' }, el('span', { class: 'spinner' }), ' 处理中…') : null));
    }
    if (g.confirm) {
      const c = g.confirm;
      box.appendChild(el('div', { class: 'confirm' },
        el('div', {}, c.message),
        el('div', { class: 'actions' }, c.labels.map((label, i) => btn(label, i === 0 ? 'primary' : '', () => c.resolve(i))))));
    }
    box.hidden = !box.firstChild;
  }

  /** 「换个写法」：单句 3 种专业方向替代 */
  async function loadAlternatives(card) {
    if (card.altsLoading) return;
    if (!settings.apiKey) { showSetupNotice(); return; }
    card.altsLoading = true;
    card.altsError = '';
    const seq = itemSeq;
    rerender();
    try {
      const meta = await host.getMeta();
      const avoid = [];
      if (card.result) avoid.push(card.result.corrected, card.result.better);
      (card.alts || []).forEach(a => avoid.push(a.text));
      card.altsSeen.forEach(t => avoid.push(t));
      avoid.push(card.current);
      const uniq = Array.from(new Set(avoid.filter(Boolean).map(s => s.trim())))
        .filter(s => TU.normalize(s) !== TU.normalize(card.original));
      const ctx = { subject: meta.subject, composeType: meta.composeType, quoted: live.quoted || fullState.quoted || '', paragraph: card.paragraph };
      const req = AI.buildAlternativesRequest(card.original, ctx, settings, uniq);
      const r = await callAI(Object.assign({}, req, { timeoutMs: 60000 }));
      if (seq !== itemSeq) return;
      const alts = AI.normalizeAlternatives(r.json, card.original, settings);
      card.altsSeen = card.altsSeen.concat((card.alts || []).map(a => a.text));
      card.alts = alts;
      card.altsRound += 1;
    } catch (e) {
      card.altsError = AI.describeError(e);
      if (e && e.kind === 'no_key') showSetupNotice();
    } finally {
      card.altsLoading = false;
      rerender();
    }
  }

  function cardSignature(card, focus) {
    return [card.id, card.status, card.busy ? 1 : 0, groupBusy(card) ? 1 : 0, card.current, card.history.length, card.altsLoading ? 1 : 0,
      card.altsRound, card.altsError, card.confirm ? card.confirm.message : '', focus ? 1 : 0, card.failNote,
      card.showDiff ? 1 : 0, JSON.stringify(card.diffShown || {}), card.refiningIdx,
      card.result ? card.result.corrected + card.result.better : '',
      card.versions ? card.versionsRound + '|' + card.versions.map(v => v.text).join('\u0004') : '',
      card.source === 'rewrite' && rwRunning ? 'running' : ''].join('\u0001');
  }

  function renderInto(container, items, renderFn) {
    const sig = items.map(it => cardSignature(it.card, it.focus)).join('\u0002');
    if (container.dataset.sig === sig) return;
    container.dataset.sig = sig;
    clear(container);
    items.forEach(it => container.appendChild(renderFn(it.card, it.focus)));
  }

  function renderConfirm(card) {
    if (!card.confirm) return null;
    const c = card.confirm;
    return el('div', { class: 'confirm' },
      el('div', {}, c.message),
      el('div', { class: 'actions' }, c.labels.map((label, i) => btn(label, i === 0 ? 'primary' : '', () => c.resolve(i)))));
  }

  function renderAlternatives(card) {
    if (!card.altsLoading && !card.alts && !card.altsError) return null;
    const box = el('div', { class: 'alts' }, el('div', { class: 'cap' }, '更多专业方向写法'));
    const busy = card.busy || card.altsLoading || groupBusy(card);
    if (card.altsError) box.appendChild(el('div', { class: 'warn' }, card.altsError));
    (card.alts || []).forEach(a => {
      const inUse = TU.normalize(a.text) === TU.normalize(card.current);
      box.appendChild(el('div', { class: 'alt' + (inUse ? ' in-use' : '') },
        el('div', { class: 'alt-head' },
          el('span', { class: 'dir-pill dir-' + (a.direction || 'executive') }, a.label),
          inUse ? el('span', { class: 'chip ok' }, '正在使用') : null),
        a.angle ? el('div', { class: 'alt-angle' }, a.angle) : null,
        el('div', { class: 'text' }, a.text),
        a.warnings.map(w => el('div', { class: 'warn' }, '⚠ ' + w)),
        el('div', { class: 'actions' },
          btn(inUse ? '已使用' : '用这个', inUse ? '' : 'primary', () => applyCard(card, a.text), busy || inUse),
          btn('复制', 'ghost', () => copyWithToast(a.text)))));
    });
    if (card.altsLoading) box.appendChild(el('div', { class: 'muted small loading' }, el('span', { class: 'spinner' }), ' DeepSeek Flash 正在构思 3 种专业表达…'));
    else box.appendChild(el('div', { class: 'actions' }, btn('再换一批', 'ghost', () => loadAlternatives(card), busy)));
    return box;
  }

  /** 建议卡片（边写边查 / 全文检查 / 逐段保格式改写共用） */
  function renderCard(card, focus) {
    const res = card.result || { issues: [], warnings: [], changed: false, corrected: card.original, better: '', betterWarnings: [], betterExplain: '', why: '' };
    const applied = card.status === 'applied';
    const busy = card.busy || groupBusy(card);
    const isBlockRw = card.source === 'rewriteBlock';
    const box = el('div', { class: 'card' + (focus ? ' focus' : '') + (applied ? ' is-applied' : '') });
    const types = Array.from(new Set(res.issues.map(i => i.type)));

    const headLeft = el('div', { class: 'card-head-left' },
      focus ? el('span', { class: 'chip badge' }, '正在写') : null,
      applied ? el('span', { class: 'chip ok' }, '✓ 已替换') : types.map(t => el('span', { class: 'chip t-' + t }, AI.ISSUE_TYPES[t] || t)),
      !applied && !types.length ? el('span', { class: 'chip t-tone' }, isBlockRw ? '段落改写' : '表达优化') : null,
      card.busy ? el('span', { class: 'muted small' }, el('span', { class: 'spinner' }), ' 处理中') : null);

    const canToggleDiff = applied || res.changed;
    const diffBtn = canToggleDiff
      ? el('button', {
        type: 'button',
        class: 'btn xs ghost',
        onclick: () => { card.showDiff = !card.showDiff; rerender(); }
      }, card.showDiff ? '干净预览' : '对比原文')
      : null;

    box.appendChild(el('div', { class: 'card-head' }, headLeft, diffBtn));

    if (applied) {
      box.appendChild(card.showDiff
        ? el('div', { class: 'diff' }, diffNodes(card.original, card.current))
        : el('div', { class: 'rw-text' }, card.current));
      const terms = TU.parseTerms(settings.terms);
      TU.invariantWarnings(card.original, card.current, terms).forEach(w => box.appendChild(el('div', { class: 'warn' }, '⚠ ' + w)));
      box.appendChild(el('div', { class: 'actions' },
        btn('撤销', 'primary', () => undoCard(card), busy),
        btn('换个写法', '', () => loadAlternatives(card), busy || card.altsLoading),
        btn('收起', 'ghost', () => dismissCard(card), busy)));
    } else {
      if (res.changed) {
        box.appendChild(card.showDiff
          ? el('div', { class: 'diff' }, diffNodes(card.original, res.corrected))
          : el('div', { class: 'rw-text' }, res.corrected));
      } else {
        box.appendChild(el('div', { class: 'diff' }, card.original));
      }
      if (res.why) box.appendChild(el('div', { class: 'block-why' }, '提升点：' + res.why));
      if (res.issues.length) {
        box.appendChild(el('ul', { class: 'issue-list' }, res.issues.map(i => el('li', {},
          el('span', { class: 'fix' }, (i.original || '∅') + ' → ' + (i.suggestion || '（删除）')),
          i.explain ? el('span', { class: 'why' }, '　' + i.explain) : null))));
      }
      res.warnings.forEach(w => box.appendChild(el('div', { class: 'warn' }, '⚠ ' + w)));
      if (card.failNote) box.appendChild(el('div', { class: 'warn' }, card.failNote));
      box.appendChild(el('div', { class: 'actions' },
        res.changed ? btn('替换', 'primary', () => applyCard(card, res.corrected), busy) : null,
        btn('换个写法', '', () => loadAlternatives(card), busy || card.altsLoading),
        btn('忽略', 'ghost', () => ignoreCard(card), busy),
        res.changed ? btn('复制', 'ghost', () => copyWithToast(res.corrected)) : null));
      if (res.better) {
        box.appendChild(el('div', { class: 'better' },
          el('div', { class: 'cap' }, '更地道专业的商务写法'),
          el('div', { class: 'text' }, res.better),
          res.betterExplain ? el('div', { class: 'note' }, res.betterExplain) : null,
          res.betterWarnings.map(w => el('div', { class: 'warn' }, '⚠ ' + w)),
          el('div', { class: 'actions' },
            btn('用这个', 'primary', () => applyCard(card, res.better), busy),
            btn('复制', 'ghost', () => copyWithToast(res.better)))));
      }
    }
    append(box, renderConfirm(card));
    append(box, renderAlternatives(card));
    return box;
  }

  // ---------------------------------------------------------------------------
  // 边写边查
  // ---------------------------------------------------------------------------
  const live = {
    timer: null, busy: false, gen: 0, prevMine: null, quoted: '', lastChangeAt: 0,
    dirty: new Map(), inFlight: new Set(), cache: new Map(), present: new Set(),
    focus: null, focusPara: '', lastCallAt: 0, history: [], hostError: false, running: false, bulkHint: false
  };

  function presentKeys(text) {
    return new Set(TU.segmentSentences(text).map(s => TU.sentenceKey(s.text)));
  }

  function rebaseLive() {
    live.prevMine = null;
    const gen = ++live.gen;
    host.getDraft().then(draft => {
      if (gen !== live.gen || live.prevMine !== null) return;
      live.prevMine = draft.mine || '';
      live.present = presentKeys(live.prevMine);
      for (const k of Array.from(live.dirty.keys())) if (!live.present.has(k)) live.dirty.delete(k);
    }).catch(() => {});
  }

  function resetLive() {
    live.prevMine = null; live.gen += 1; live.quoted = ''; live.lastChangeAt = 0;
    live.dirty.clear(); live.inFlight.clear(); live.present = new Set();
    live.focus = null; live.focusPara = ''; live.history = []; live.bulkHint = false;
    for (const [id, card] of Array.from(cards)) if (card.source === 'live') cards.delete(id);
    liveCardByKey.clear();
    renderLive();
  }

  function scheduleTick(delay) {
    clearTimeout(live.timer);
    live.timer = setTimeout(async () => {
      const t0 = Date.now();
      await liveTick();
      if (!live.running) return;
      const took = Date.now() - t0;
      const base = inOutlook ? 1000 : 700;
      scheduleTick(took > 400 ? Math.min(4000, base + took * 2) : base);
    }, delay);
  }
  function startLive() { if (live.running) return; live.running = true; scheduleTick(0); }
  function stopLive() { live.running = false; clearTimeout(live.timer); live.timer = null; }

  function applyLiveToggle() {
    $('#liveToggle').checked = !!settings.liveEnabled;
    const compose = host && host.isCompose();
    if (settings.liveEnabled && compose) {
      startLive();
      setLiveStatus(settings.apiKey ? 'idle' : 'nokey');
    } else {
      stopLive();
      setLiveStatus(!compose ? 'nocompose' : 'off');
    }
  }

  async function liveTick() {
    if (live.busy || writeLock) return;
    live.busy = true;
    const gen = live.gen;
    try {
      const draft = await host.getDraft();
      if (gen !== live.gen || writeLock) return;
      if (live.hostError) { live.hostError = false; setLiveStatus('idle'); }
      const mine = draft.mine || '';
      live.quoted = draft.quoted || '';

      if (live.prevMine === null) {
        live.prevMine = mine;
        live.present = presentKeys(mine);
        for (const k of Array.from(live.dirty.keys())) if (!live.present.has(k)) live.dirty.delete(k);
        renderLive();
        return;
      }

      if (mine !== live.prevMine) {
        const ch = TU.changedSentences(live.prevMine, mine);
        live.prevMine = mine;
        live.lastChangeAt = Date.now();
        const focus = ch.caret >= 0 ? TU.sentenceAt(mine, ch.caret) : null;
        const newCheckable = ch.sentences.filter(s => TU.isCheckableEnglish(s.text) && !live.cache.has(TU.sentenceKey(s.text)));
        if (newCheckable.length > 6) {
          live.bulkHint = true;
        } else {
          for (const s of ch.sentences) {
            const k = TU.sentenceKey(s.text);
            if (!live.cache.has(k)) live.dirty.set(k, s.text);
          }
        }
        live.focus = focus ? { key: TU.sentenceKey(focus.text), text: focus.text } : null;
        live.focusPara = focus ? TU.paragraphAt(mine, focus.start) : '';
        live.present = presentKeys(mine);
        for (const k of Array.from(live.dirty.keys())) if (!live.present.has(k)) live.dirty.delete(k);
        setLiveStatus(live.dirty.size || live.inFlight.size ? 'typing' : 'done');
        renderLive();
        return;
      }

      if (!live.dirty.size) return;
      const idle = Date.now() - live.lastChangeAt;
      if (idle < (Number(settings.pauseMs) || 2000)) return;
      const batch = pickBatch(idle);
      if (batch.length) runLiveCheck(batch);
      else if (live.focus && live.dirty.has(live.focus.key) && !live.inFlight.size) setLiveStatus(settings.apiKey ? 'waiting' : 'nokey');
    } catch (e) {
      if (!live.hostError) {
        live.hostError = true;
        setLiveStatus('error', '读取邮件失败：' + errText(e));
      }
    } finally {
      live.busy = false;
    }
  }

  function pickBatch(idle) {
    if (!settings.apiKey) return [];
    const pause = Number(settings.pauseMs) || 2000;
    const items = [];
    for (const [key, text] of live.dirty) {
      if (live.inFlight.has(key)) continue;
      if (live.cache.has(key)) { live.dirty.delete(key); continue; }
      if (!TU.isCheckableEnglish(text)) { live.dirty.delete(key); continue; }
      const isFocus = !!live.focus && key === live.focus.key;
      if (isFocus && !TU.looksComplete(text) && idle < pause * 2) continue;
      items.push({ key, text, isFocus });
    }
    if (!items.length) return [];
    if (Date.now() - live.lastCallAt < 1500) return [];
    items.sort((a, b) => Number(b.isFocus) - Number(a.isFocus));
    return items.slice(0, 4);
  }

  async function runLiveCheck(items) {
    live.lastCallAt = Date.now();
    items.forEach(it => { live.inFlight.add(it.key); live.dirty.delete(it.key); });
    setLiveStatus('checking', items.length);
    renderLive();
    const sentences = items.map((it, i) => ({ id: i + 1, text: it.text }));
    const paragraph = live.focusPara;
    const seq = itemSeq;
    try {
      const meta = await host.getMeta();
      const req = AI.buildCheckRequest(sentences, {
        subject: meta.subject, composeType: meta.composeType, quoted: live.quoted, paragraph
      }, settings, 'live');
      const r = await callAI(Object.assign({}, req, { timeoutMs: 30000 }));
      if (seq !== itemSeq) return;
      const out = AI.normalizeCheckResult(r.json, sentences, settings);
      const byId = new Map(out.results.map(x => [x.id, x]));
      sentences.forEach((s, i) => {
        const res = byId.get(s.id) || null;
        live.cache.set(items[i].key, { status: res ? 'issues' : 'ok', result: res, text: s.text, at: Date.now(), source: 'live' });
        if (res) upsertLiveCard(s.text, res, paragraph);
        pushHistory(items[i].key);
      });
      pruneCache();
      setLiveStatus(live.dirty.size ? 'typing' : 'done');
    } catch (e) {
      const msg = AI.describeError(e);
      items.forEach(it => live.cache.set(it.key, { status: 'error', error: msg, text: it.text, at: Date.now(), source: 'live' }));
      setLiveStatus('error', msg);
      if (e && e.kind === 'no_key') showSetupNotice();
    } finally {
      items.forEach(it => live.inFlight.delete(it.key));
      renderLive();
    }
  }

  function pruneCache() {
    if (live.cache.size <= 800) return;
    const oldest = Array.from(live.cache.entries())
      .filter(([key]) => !live.present.has(key))
      .sort((a, b) => a[1].at - b[1].at)
      .slice(0, live.cache.size - 600);
    oldest.forEach(([key]) => live.cache.delete(key));
  }

  function retryErrors(silent) {
    let n = 0;
    for (const [key, entry] of Array.from(live.cache)) {
      if (entry.status === 'error') {
        live.cache.delete(key);
        if (live.present.has(key)) { live.dirty.set(key, entry.text); n++; }
      }
    }
    if (n) live.lastChangeAt = Date.now() - (Number(settings.pauseMs) || 2000) * 2;
    if (!silent) setLiveStatus(n ? 'typing' : 'idle');
  }

  function setLiveStatus(kind, arg) {
    const box = $('#liveStatus');
    box.className = 'status s-' + kind;
    const pause = ((Number(settings.pauseMs) || 2000) / 1000).toString();
    const text = {
      idle: '停顿 ' + pause + ' 秒自动检查',
      typing: '正在输入…',
      waiting: '等你写完这句…',
      checking: '正在检查' + (arg > 1 ? ' ' + arg + ' 句' : '') + '…',
      done: '已检查',
      off: '已关闭',
      nokey: '请先填写 API Key',
      nocompose: '请在写邮件或回复时使用',
      error: arg || '出错了'
    }[kind] || '';
    box.querySelector('.txt').textContent = text;
    const old = box.querySelector('.retry');
    if (old) old.remove();
    if (kind === 'error') box.appendChild(el('button', { type: 'button', class: 'btn xs ghost retry', onclick: () => retryErrors(false) }, '重试'));
  }

  function pushHistory(key) { live.history = [key].concat(live.history.filter(k => k !== key)).slice(0, 15); }

  function visibleLiveCards() {
    const f = live.focus;
    const isFocus = c => !!f && TU.segmentSentences(c.current).some(s => TU.sentenceKey(s.text) === f.key);
    const list = [];
    for (const card of cards.values()) {
      if (card.source !== 'live' || card.status === 'ignored' || card.status === 'dismissed') continue;
      if (!isPresent(card.current) && !card.busy && !card.confirm) continue;
      list.push(card);
    }
    list.sort((a, b) => (Number(isFocus(b)) - Number(isFocus(a))) || (b.at - a.at));
    return list.slice(0, 6).map(card => ({ card, focus: isFocus(card) }));
  }

  function renderLive() {
    const bulk = $('#liveBulk');
    clear(bulk);
    if (live.bulkHint) {
      append(bulk, [
        el('div', {}, '刚刚检测到一大段新内容（如粘贴），建议直接用「全文检查」或「专业改写」一次处理。'),
        el('div', { class: 'actions' },
          btn('全文检查', 'primary', () => { live.bulkHint = false; switchTab('full'); runFullCheck(); renderLive(); }),
          btn('去改写', '', () => { live.bulkHint = false; switchTab('rewrite'); renderLive(); }),
          btn('知道了', 'ghost', () => { live.bulkHint = false; renderLive(); }))
      ]);
    }
    bulk.hidden = !live.bulkHint;

    const cur = $('#liveCurrent');
    clear(cur);
    const f = live.focus;
    const showCurrent = !!f && live.present.has(f.key) && TU.isCheckableEnglish(f.text);
    if (showCurrent) {
      const entry = live.cache.get(f.key);
      let cls = 'current';
      let cap = '正在写的句子';
      if (live.inFlight.has(f.key)) cap = '正在检查这句…';
      else if (entry && entry.status === 'ok') { cls += ' ok'; cap = '✓ 这句表达自然无误'; }
      else if (entry && entry.status === 'applied') { cls += ' ok'; cap = '✓ 已替换'; }
      else if (entry && entry.status === 'issues') { cls += ' issues'; cap = '这句有改进建议（见下方）'; }
      else if (entry && entry.status === 'ignored') cap = '已忽略这句的建议';
      else if (entry && entry.status === 'error') cap = '检查未成功：' + entry.error;
      cur.className = cls;
      append(cur, [el('div', { class: 'cap' }, cap), el('div', { class: 'sent' }, f.text)]);
    }
    cur.hidden = !showCurrent;

    const items = visibleLiveCards();
    renderInto($('#liveCards'), items, renderCard);
    $('#liveHint').hidden = items.length > 0 || showCurrent;
    renderHistory();
  }

  function renderHistory() {
    const box = $('#liveHistory');
    clear(box);
    const items = live.history.map(k => live.cache.get(k)).filter(Boolean);
    $('#liveHistoryWrap').hidden = items.length === 0;
    $('#histCount').textContent = String(items.length);
    const marks = { ok: '✓', applied: '✓', replaced: '✓', issues: '!', ignored: '–', error: '×' };
    for (const e of items) {
      box.appendChild(el('div', { class: 'hist-item ' + e.status },
        el('span', { class: 'mark' }, marks[e.status] || '·'),
        el('span', {}, e.text)));
    }
  }

  function updateUndo() { $('#btnUndo').hidden = !(host && host.canUndo()); }

  async function onUndo() {
    const top = host.lastUndo();
    if (!top) { updateUndo(); return; }
    if (top.batchId) {
      const batch = Array.from(cards.values()).filter(c => {
        const h = c.history[c.history.length - 1];
        return (c.status === 'applied' || c.status === 'dismissed') && h && h.entry && h.entry.batchId === top.batchId;
      });
      if (batch.length) {
        const g = groupOf(batch[0]) || groups.full;
        if (g.busy) { toast('正在处理，请稍等一下'); return; }
        batch.forEach(c => { if (c.status === 'dismissed') c.status = 'applied'; });
        switchTab(g === groups.rwb ? 'rewrite' : 'full');
        await revertCards(g, batch, false, g === groups.rwb ? '段' : '处');
        return;
      }
    }
    const card = top.cardId ? cards.get(top.cardId) : null;
    if (card && card.history.length && card.history[card.history.length - 1].entry === top) {
      if (card.status === 'dismissed') card.status = 'applied';
      await undoCard(card);
      return;
    }
    if (!beginWrite()) return;
    try {
      const r = await revertWithPolicy(top, askInNotice);
      if (r.cancelled) return;
      if (r.ok) rebaseLive();
      toast(r.ok ? '已撤销' : reasonText(r.reason, 'undo'), r.ok ? 3000 : 8000);
    } catch (e) {
      toast('撤销失败：' + errText(e), 8000);
    } finally {
      endWrite();
      updateUndo();
      rerender();
    }
  }

  // ---------------------------------------------------------------------------
  // 全文检查
  // ---------------------------------------------------------------------------
  const fullState = { running: false, quoted: '' };

  async function runFullCheck() {
    if (fullState.running) return;
    if (!host.isCompose()) { toast('请在写邮件或回复时使用'); return; }
    if (!settings.apiKey) { showSetupNotice(); return; }
    if (!abandonPendingWrites()) return;
    const seq = itemSeq;
    fullState.running = true;
    const done = setBusy($('#btnFull'), '正在检查…');
    const sk = $('#fullSkeleton');
    if (sk) sk.hidden = false;
    const ov = $('#fullOverall');
    clear(ov);
    fullCardIds.forEach(id => cards.delete(id));
    fullCardIds = [];
    groups.full.confirm = null;
    renderFullCards();
    try {
      const draft = await host.getDraft();
      const meta = await host.getMeta();
      fullState.quoted = draft.quoted || '';
      const mine = toLF(draft.mine);
      const sigAt = TU.findSignatureStart(mine);
      const body = sigAt >= 0 ? mine.slice(0, sigAt) : mine;
      const uniq = [];
      const where = new Map();
      TU.segmentSentences(body).forEach(s => {
        if (!TU.isCheckableEnglish(s.text)) return;
        const k = TU.sentenceKey(s.text);
        if (!where.has(k)) { where.set(k, []); uniq.push(s); }
        where.get(k).push(s);
      });
      if (!uniq.length) { ov.appendChild(el('p', { class: 'hint' }, '没有找到需要检查的英文句子。')); return; }
      let note = '';
      let sentences = uniq;
      if (sentences.length > 60) { sentences = sentences.slice(0, 60); note = '内容较长，本次仅检查了前 60 句。'; }
      const list = sentences.map((s, i) => ({ id: i + 1, text: s.text }));
      const req = AI.buildCheckRequest(list, { subject: meta.subject, composeType: meta.composeType, quoted: draft.quoted }, settings, 'full');
      const r = await callAI(Object.assign({}, req, { timeoutMs: 120000 }));
      if (seq !== itemSeq) return;
      const out = AI.normalizeCheckResult(r.json, list, settings);
      list.forEach(s => {
        const res = out.results.find(x => x.id === s.id) || null;
        const key = TU.sentenceKey(s.text);
        const prev = live.cache.get(key);
        if (!prev || prev.source !== 'live') live.cache.set(key, { status: res ? 'issues' : 'ok', result: res, text: s.text, at: Date.now(), source: 'full' });
      });
      out.results.forEach(res => {
        const spots = where.get(TU.sentenceKey(res.original)) || [];
        if (!spots.length) { fullCardIds.push(newCard('full', res.original, { result: res }).id); return; }
        spots.forEach(s => fullCardIds.push(newCard('full', res.original, { result: res, ctx: TU.contextAt(mine, s.start, s.end) }).id));
      });
      ov.appendChild(el('div', { class: 'overall' },
        el('div', { class: 'cap' }, '整体评价'),
        el('div', {}, out.overall || '（AI 未返回整体评价）'),
        el('div', { class: 'muted small mt' },
          '已检查 ' + list.length + ' 句，' + (out.results.length ? '发现 ' + out.results.length + ' 句可改进。' : '未发现需要修改之处。') +
          (sigAt >= 0 ? ' 已跳过签名。' : '') + (note ? ' ' + note : ''))));
      if (!out.results.length) ov.appendChild(el('div', { class: 'allgood' }, '✓ 整封邮件语法与表达都很棒'));
      renderFullCards();
      live.bulkHint = false;
      renderLive();
    } catch (e) {
      ov.appendChild(el('div', { class: 'warn' }, AI.describeError(e)));
      if (e && e.kind === 'no_key') showSetupNotice();
    } finally {
      fullState.running = false;
      if (sk) sk.hidden = true;
      done();
    }
  }

  function fullCards() { return fullCardIds.map(id => cards.get(id)).filter(Boolean); }

  function renderFullCards() {
    const list = fullCards();
    const nFix = countKind(list, pickCorrected, 'ok');
    const hasBetter = list.some(c => c.status === 'open' && c.result && c.result.better);
    const nBetter = countKind(list, pickBetter, 'ok');
    const terms = TU.parseTerms(settings.terms);
    const nReview = list.filter(c => batchKind(c, pickCorrected, terms) === 'review' || batchKind(c, pickBetter, terms) === 'review').length;
    const nApplied = list.filter(c => c.status === 'applied').length;
    const buttons = [];
    if (nFix) buttons.push(['全部改正（' + nFix + '）', 'primary', () => applyGroup(groups.full, fullCards(), pickCorrected)]);
    if (hasBetter && nBetter) buttons.push(['全部用更专业写法（' + nBetter + '）', nFix ? '' : 'primary', () => applyGroup(groups.full, fullCards(), pickBetter)]);
    if (nApplied) buttons.push(['撤销全部（' + nApplied + '）', '', () => revertCards(groups.full, fullCards(), true)]);
    const info = nReview && list.length ? nReview + ' 处建议改动了数字/术语，已跳过批量替换，请单独核对。' : '';
    renderGroupBar($('#fullBar'), groups.full, buttons, info);
    const items = list.filter(c => c.status !== 'ignored' && c.status !== 'dismissed').map(card => ({ card, focus: false }));
    renderInto($('#fullCards'), items, renderCard);
  }

  // ---------------------------------------------------------------------------
  // 专业改写 v2.0（多方向对比 / 定向深改 / 整封重构 / 逐段保格式 / 中文直写 / 单卡微调）
  // ---------------------------------------------------------------------------
  const rwPrefs = {
    source: 'all',        // 'all' | 'selection' | 'chinese'
    wholeMode: 'holistic',// 'holistic' | 'blocks'
    direction: 'multi',   // 'multi' | direction.id
    strength: 'deep',     // 'light' | 'deep' | 'restructure'
    scenario: 'auto'
  };
  let rwRunning = false;
  let rwBlock = null;

  function loadRwPrefs() {
    const saved = store.get('rwPrefs', null);
    if (saved && typeof saved === 'object') {
      if (['all', 'selection', 'chinese'].indexOf(saved.source) >= 0) rwPrefs.source = saved.source;
      if (['holistic', 'blocks'].indexOf(saved.wholeMode) >= 0) rwPrefs.wholeMode = saved.wholeMode;
      if (saved.direction === 'multi' || AI.DIRECTIONS.some(d => d.id === saved.direction)) rwPrefs.direction = saved.direction;
      if (AI.STRENGTHS.some(s => s.id === saved.strength)) rwPrefs.strength = saved.strength;
      if (AI.SCENARIOS.some(s => s.id === saved.scenario)) rwPrefs.scenario = saved.scenario;
    }
  }
  function saveRwPrefs() { store.set('rwPrefs', rwPrefs); }

  function updateRewriteUI() {
    document.querySelectorAll('input[name="rwSource"]').forEach(r => { r.checked = r.value === rwPrefs.source; });
    document.querySelectorAll('input[name="rwWholeMode"]').forEach(r => { r.checked = r.value === rwPrefs.wholeMode; });
    $('#rwWholeModeWrap').hidden = rwPrefs.source !== 'all';
    $('#rwChineseWrap').hidden = rwPrefs.source !== 'chinese';

    const scenario = AI.getScenario(rwPrefs.scenario);
    const isBlocks = rwPrefs.source === 'all' && rwPrefs.wholeMode === 'blocks';
    const isMulti = rwPrefs.direction === 'multi';
    const descEl = $('#dirDesc');
    const tagEl = $('#dirModeTag');

    if (isBlocks && isMulti) {
      const defDir = AI.getDirection(scenario.multi[0]);
      tagEl.textContent = '逐段保格式 · 单方向';
      descEl.textContent = '逐段模式默认按当前场景首选方向「' + defDir.label + '」原地升级；如需同时对比 3 种专业风格，请选「整体多方向改写」。';
    } else if (isMulti) {
      const names = scenario.multi.map(id => AI.getDirection(id).label).join(' · ');
      tagEl.textContent = '一次对比 3 种风格';
      descEl.textContent = '将针对当前场景生成 3 个差异鲜明的专业版本：' + names + '。';
    } else {
      const dir = AI.getDirection(rwPrefs.direction);
      tagEl.textContent = isBlocks ? '逐段定向升级' : '定向深改 · 2 版本';
      descEl.textContent = dir.label + '：' + dir.desc + '。';
    }

    const btnEl = $('#btnRewrite');
    const labelSpan = btnEl.querySelector('span:last-child');
    if (labelSpan && !rwRunning) {
      if (rwPrefs.source === 'chinese') {
        labelSpan.textContent = isMulti ? '中文直写 3 版专业英文' : '中文直写「' + AI.getDirection(rwPrefs.direction).label + '」英文';
      } else if (isBlocks) {
        labelSpan.textContent = '逐段保格式改写整封邮件';
      } else if (isMulti) {
        labelSpan.textContent = '生成 3 个专业方向改写';
      } else {
        labelSpan.textContent = '按「' + AI.getDirection(rwPrefs.direction).label + '」深度改写';
      }
    }
  }

  function buildRewriteControls() {
    // 1. 专业方向芯片（多方向对比 + 6 个具体方向）
    const chips = $('#dirChips');
    clear(chips);
    chips.appendChild(el('label', { class: 'is-multi' },
      el('input', {
        type: 'radio', name: 'rwDir', value: 'multi', checked: rwPrefs.direction === 'multi',
        onchange: () => { rwPrefs.direction = 'multi'; saveRwPrefs(); updateRewriteUI(); }
      }),
      el('span', {}, '✨ 多方向对比')));

    AI.DIRECTIONS.forEach(d => {
      chips.appendChild(el('label', {},
        el('input', {
          type: 'radio', name: 'rwDir', value: d.id, checked: rwPrefs.direction === d.id,
          onchange: () => { rwPrefs.direction = d.id; saveRwPrefs(); updateRewriteUI(); }
        }),
        el('span', {},
          el('i', { class: 'dot', style: 'background:var(--dir-' + d.color + ')' }),
          d.label)));
    });

    // 2. 外贸 / 供应链场景
    const sel = $('#scenario');
    clear(sel);
    AI.SCENARIOS.forEach(s => sel.appendChild(el('option', { value: s.id }, s.label)));
    sel.value = rwPrefs.scenario;
    sel.addEventListener('change', () => { rwPrefs.scenario = sel.value; saveRwPrefs(); updateRewriteUI(); });

    // 3. 改写力度
    const strBox = $('#strengthSeg');
    clear(strBox);
    AI.STRENGTHS.forEach(st => {
      strBox.appendChild(el('label', { title: st.desc },
        el('input', {
          type: 'radio', name: 'rwStrength', value: st.id, checked: rwPrefs.strength === st.id,
          onchange: () => { rwPrefs.strength = st.id; saveRwPrefs(); }
        }),
        el('span', {}, st.label)));
    });

    // 4. 快捷补充要求芯片
    const qBox = $('#rwQuickExtras');
    clear(qBox);
    AI.QUICK_EXTRAS.forEach(q => {
      qBox.appendChild(el('button', {
        type: 'button',
        class: 'q-chip',
        onclick: () => {
          const inp = $('#rwExtra');
          const cur = inp.value.trim();
          if (cur.includes(q.text)) return;
          inp.value = cur ? cur + '；' + q.text : q.text;
          inp.focus();
        }
      }, '+ ' + q.label));
    });

    // 5. 范围与整封模式监听
    document.querySelectorAll('input[name="rwSource"]').forEach(r => {
      r.addEventListener('change', () => {
        if (!r.checked) return;
        rwPrefs.source = r.value;
        saveRwPrefs();
        updateRewriteUI();
        if (r.value === 'chinese') $('#rwChineseInput').focus();
      });
    });
    document.querySelectorAll('input[name="rwWholeMode"]').forEach(r => {
      r.addEventListener('change', () => {
        if (!r.checked) return;
        rwPrefs.wholeMode = r.value;
        saveRwPrefs();
        updateRewriteUI();
      });
    });

    updateRewriteUI();
  }

  function rewriteNotice(msg) {
    const out = $('#rewriteMsg');
    clear(out);
    if (msg) out.appendChild(el('div', { class: 'warn' }, msg));
  }

  function clearRewriteResults() {
    if (rewriteCardId) cards.delete(rewriteCardId);
    rewriteCardId = null;
    if (rwBlock) rwBlock.cardByBlock.forEach(id => cards.delete(id));
    rwBlock = null;
    groups.rwb.confirm = null;
  }

  function isRewritableBlock(text) {
    if (TU.isTableLike(text)) return false;
    const words = (String(text).match(/[A-Za-z][A-Za-z'’-]*/g) || []).length;
    return words >= 2 || /[㐀-鿿豈-﫿]/.test(text);
  }

  async function runRewrite(regenerate) {
    if (rwRunning) return;
    rewriteNotice('');
    if (!host.isCompose()) { rewriteNotice('请在写邮件或回复时使用。'); return; }
    if (!settings.apiKey) { showSetupNotice(); return; }
    if (groups.rwb.busy) { toast('正在写回邮件，请稍等一下再试'); return; }
    if (!abandonPendingWrites()) return;

    if (regenerate) {
      if (rwBlock) return runBlockRewrite('', rwBlock.source, true);
      const prevCard = rewriteCardId ? cards.get(rewriteCardId) : null;
      if (prevCard) return runVersionsRewrite(prevCard.original, prevCard.rwSource, true);
      return;
    }

    const source = rwPrefs.source;
    let text = '';
    try {
      if (source === 'chinese') {
        text = $('#rwChineseInput').value.trim();
        if (!text) {
          rewriteNotice('请先在上方输入框用中文写下你想表达的邮件要点，再点击生成。');
          $('#rwChineseInput').focus();
          return;
        }
        return runVersionsRewrite(text, 'chinese', false);
      }
      if (source === 'selection') {
        try { text = await host.getSelectedText(); } catch (e) { text = ''; }
        if (!text.trim()) {
          rewriteNotice('当前没有选中邮件文字。请先选中要改写的内容，或点击上方「整封邮件」直接改写全文。');
          return;
        }
        return runVersionsRewrite(text.trim(), 'selection', false);
      }
      // source === 'all'
      const rawMine = toLF((await host.getDraft()).mine || '');
      if (!rawMine.trim()) {
        rewriteNotice('邮件正文里还没有你写的内容。你可以先输入草稿，或切换到「中文直写」直接生成。');
        return;
      }
      if (rwPrefs.wholeMode === 'blocks') {
        return runBlockRewrite(rawMine, 'all', false);
      }
      // 整体多方向改写：自动剥离签名后再送给 AI
      const sigAt = TU.findSignatureStart(rawMine);
      const bodyOnly = (sigAt >= 0 ? rawMine.slice(0, sigAt) : rawMine).trim();
      if (!bodyOnly) {
        rewriteNotice('正文除了签名之外没有需要改写的内容。');
        return;
      }
      return runVersionsRewrite(bodyOnly, 'all', false);
    } catch (e) {
      rewriteNotice('读取邮件内容失败：' + errText(e));
    }
  }

  /** 多方向 / 定向深改 / 中文直写（生成 2~3 个高品质专业版本） */
  async function runVersionsRewrite(text, source, regenerate) {
    const prevCard = rewriteCardId ? cards.get(rewriteCardId) : null;
    rwRunning = true;
    const seq = itemSeq;
    const done = setBusy($('#btnRewrite'), '正在生成…');
    const sk = $('#rewriteSkeleton');
    const skTxt = $('#rewriteSkText');
    if (skTxt) {
      skTxt.textContent = settings.model === 'deepseek-flash'
        ? (settings.rewriteThinking !== false
          ? 'DeepSeek Flash（轻思考）正在按专业方向深度重构…'
          : 'DeepSeek Flash 正在生成多方向改写…')
        : '正在调用 ' + settings.model + ' 生成专业改写…';
    }
    if (sk) sk.hidden = false;
    if (prevCard && regenerate) prevCard.busy = true;
    renderRewrite();
    try {
      const draft = await host.getDraft();
      const meta = await host.getMeta();
      const avoid = regenerate && prevCard ? prevCard.versionsSeen.concat(prevCard.versions.map(v => v.text)) : [];
      const req = AI.buildRewriteRequest(text, { subject: meta.subject, quoted: draft.quoted }, settings, {
        directionId: rwPrefs.direction,
        scenarioId: rwPrefs.scenario,
        strengthId: rwPrefs.strength,
        extra: $('#rwExtra').value,
        avoid,
        fromChinese: source === 'chinese',
        wholeEmail: source === 'all'
      });
      const r = await callAI(Object.assign({}, req, { timeoutMs: 120000 }));
      if (seq !== itemSeq) return;
      const res = AI.normalizeRewriteResult(r.json, text, settings);
      if (regenerate && prevCard) {
        prevCard.versionsSeen = avoid;
        prevCard.versions = res.versions;
        prevCard.notes = res.notes;
        prevCard.diffShown = {};
        prevCard.versionsRound += 1;
      } else {
        clearRewriteResults();
        const card = newCard('rewrite', text, {
          versions: res.versions,
          notes: res.notes,
          versionsSeen: [],
          versionsRound: 1,
          rwSource: source,
          diffShown: {}
        });
        rewriteCardId = card.id;
      }
      setTimeout(() => {
        const resEl = $('#rewriteResults');
        if (resEl && typeof resEl.scrollIntoView === 'function') resEl.scrollIntoView({ behavior: 'smooth', block: 'start' });
      }, 60);
    } catch (e) {
      rewriteNotice(AI.describeError(e));
      if (e && e.kind === 'no_key') showSetupNotice();
    } finally {
      if (prevCard) prevCard.busy = false;
      if (sk) sk.hidden = true;
      rwRunning = false;
      done();
      updateRewriteUI();
      rerender();
    }
  }

  /** 单张改写版本下的快捷微调（更简短 / 更委婉 / 更坚定 / 更地道） */
  async function refineVersion(card, idx, refineAction) {
    if (card.busy || rwRunning || card.refiningIdx >= 0) return;
    if (!settings.apiKey) { showSetupNotice(); return; }
    const v = card.versions && card.versions[idx];
    if (!v) return;
    const seq = itemSeq;
    card.refiningIdx = idx;
    renderRewrite();
    try {
      const meta = await host.getMeta();
      const req = AI.buildRefineRequest(card.original, v.text, refineAction, { subject: meta.subject }, settings);
      const r = await callAI(Object.assign({}, req, { timeoutMs: 90000 }));
      if (seq !== itemSeq) return;
      const baseLabel = v.label.replace(/\s*·\s*(更简短|更委婉|更坚定|更地道)$/, '');
      const refined = AI.normalizeRefineResult(r.json, card.original, baseLabel + ' · ' + refineAction.label, v.direction, settings);
      card.versions[idx] = refined;
      card.versionsRound += 1;
      toast('已微调为「' + refineAction.label + '」', 2500);
    } catch (e) {
      toast('微调失败：' + AI.describeError(e), 6000);
    } finally {
      card.refiningIdx = -1;
      renderRewrite();
    }
  }

  /** 逐段保格式改写（适合含加粗、项目符号、SKU 清单、签名图片的 Outlook 邮件） */
  async function runBlockRewrite(text, source, regenerate) {
    const prev = regenerate ? rwBlock : null;
    let list;
    let info = '';
    if (prev) {
      list = prev.blocks.filter(b => {
        const c = cards.get(prev.cardByBlock.get(b.id));
        return !(c && (c.status === 'applied' || c.status === 'ignored' || c.history.length));
      });
      if (!list.length) { rewriteNotice('所有段落都已替换或忽略。不满意可先点「撤销全部」再重新生成。'); return; }
    } else {
      const src = toLF(text);
      const candidates = TU.splitBlocks(src, { excludeSignature: source === 'all' }).filter(b => isRewritableBlock(b.text));
      if (!candidates.length) { rewriteNotice('没有找到需要改写的正文段落（SKU 数据行与签名已自动跳过）。'); return; }
      const kept = [];
      let total = 0;
      for (const b of candidates) {
        if (kept.length >= 80 || (kept.length && total + b.text.length > 9000)) break;
        kept.push(b);
        total += b.text.length;
      }
      if (kept.length < candidates.length) info = '内容较长，本次改写了前 ' + kept.length + ' 段。';
      list = kept.map((b, i) => ({
        id: i + 1,
        text: b.text,
        ctx: source === 'all' ? TU.contextAt(src, b.start, b.end) : null,
        around: [kept[i - 1], b, kept[i + 1]].filter(Boolean).map(x => x.text).join('\n')
      }));
    }
    const avoidFor = b => {
      if (!prev) return [];
      const c = cards.get(prev.cardByBlock.get(b.id));
      return (prev.seen.get(b.id) || []).concat(c && c.result ? [c.result.corrected] : []);
    };

    rwRunning = true;
    const seq = itemSeq;
    const done = setBusy($('#btnRewrite'), '逐段改写中…');
    const sk = $('#rewriteSkeleton');
    if (sk && !prev) sk.hidden = false;
    const lockedGroup = !!rwBlock;
    if (lockedGroup) groups.rwb.busy = true;
    rerender();
    try {
      const draft = await host.getDraft();
      const meta = await host.getMeta();
      const avoid = [].concat.apply([], list.map(avoidFor));
      const req = AI.buildBlockRewriteRequest(list, { subject: meta.subject, quoted: draft.quoted }, settings, {
        directionId: rwPrefs.direction,
        scenarioId: rwPrefs.scenario,
        strengthId: rwPrefs.strength,
        extra: $('#rwExtra').value,
        avoid
      });
      const r = await callAI(Object.assign({}, req, { timeoutMs: 180000 }));
      if (seq !== itemSeq) return;
      const out = AI.normalizeBlockRewrite(r.json, list, settings);
      const byId = new Map(out.results.map(x => [x.id, x]));
      let state = prev;
      if (!state) {
        clearRewriteResults();
        state = rwBlock = { source, blocks: list, cardByBlock: new Map(), seen: new Map(), notes: '', info };
      }
      list.forEach(b => {
        if (prev) state.seen.set(b.id, avoidFor(b).slice(-3));
        const old = cards.get(state.cardByBlock.get(b.id));
        if (old) cards.delete(old.id);
        state.cardByBlock.delete(b.id);
        const res = byId.get(b.id);
        if (res) state.cardByBlock.set(b.id, newCard('rewriteBlock', b.text, { result: res, ctx: b.ctx, paragraph: b.around, showDiff: false }).id);
      });
      state.notes = out.notes;
      if (prev && !out.results.length) toast('AI 没有给出新改法，可调整专业方向或力度后再试。', 6000);
      else setTimeout(() => {
        const blkEl = $('#rwBlock');
        if (blkEl && typeof blkEl.scrollIntoView === 'function') blkEl.scrollIntoView({ behavior: 'smooth', block: 'start' });
      }, 60);
    } catch (e) {
      rewriteNotice(AI.describeError(e));
      if (e && e.kind === 'no_key') showSetupNotice();
    } finally {
      if (lockedGroup) groups.rwb.busy = false;
      if (sk) sk.hidden = true;
      rwRunning = false;
      done();
      updateRewriteUI();
      rerender();
    }
  }

  function rwBlockCards() {
    if (!rwBlock) return [];
    return rwBlock.blocks.map(b => cards.get(rwBlock.cardByBlock.get(b.id))).filter(Boolean);
  }

  function renderRewrite() {
    const card = rewriteCardId ? cards.get(rewriteCardId) : null;
    renderInto($('#rewriteResults'), card ? [{ card, focus: false }] : [], renderRewriteBody);
    renderBlockRewrite();
  }

  function renderBlockRewrite() {
    const wrap = $('#rwBlock');
    const head = $('#rwBlockHead');
    wrap.hidden = !rwBlock;
    if (!rwBlock) {
      clear(head); head.dataset.sig = '';
      renderGroupBar($('#rwBar'), groups.rwb, [], '');
      renderInto($('#rwCards'), [], renderCard);
      return;
    }
    const list = rwBlockCards();
    const skipNote = 'SKU 数据行和签名已自动保护。';
    const summary = '共 ' + rwBlock.blocks.length + ' 段，' + (list.length ? list.length + ' 段有专业改写建议。' : 'AI 认为各段已足够地道。') +
      skipNote + (rwBlock.info ? ' ' + rwBlock.info : '');
    const sig = rwBlock.notes + '\u0001' + summary;
    if (head.dataset.sig !== sig) {
      head.dataset.sig = sig;
      clear(head);
      head.appendChild(el('div', { class: 'overall' },
        el('div', { class: 'cap' }, '逐段保格式改写'),
        rwBlock.notes ? el('div', {}, rwBlock.notes) : null,
        el('div', { class: 'muted small mt' }, summary)));
    }
    const nOpen = countKind(list, pickCorrected, 'ok');
    const nReview = countKind(list, pickCorrected, 'review');
    const nApplied = list.filter(c => c.status === 'applied').length;
    const buttons = [];
    if (nOpen) buttons.push(['全部替换（' + nOpen + ' 段）', 'primary', () => applyGroup(groups.rwb, rwBlockCards(), pickCorrected, '段')]);
    if (nApplied) buttons.push(['撤销全部（' + nApplied + ' 段）', '', () => revertCards(groups.rwb, rwBlockCards(), true, '段')]);
    buttons.push(['换一批写法', '', () => runRewrite(true)]);
    const info = nReview ? nReview + ' 段改动了数字/术语或差异较大，已跳过批量替换，请单独核对。' : '';
    renderGroupBar($('#rwBar'), groups.rwb, buttons, info, rwRunning);
    const items = list.filter(c => c.status !== 'ignored' && c.status !== 'dismissed').map(c => ({ card: c, focus: false }));
    renderInto($('#rwCards'), items, renderCard);
  }

  function renderRewriteBody(card) {
    const wrap = el('div', { class: 'rw-wrap' });
    const busy = card.busy || rwRunning || card.refiningIdx >= 0;
    const isChineseOnly = card.rwSource === 'chinese' || (/[㐀-鿿豈-﫿]/.test(card.original) && !/[A-Za-z]{12,}/.test(card.original));

    if (card.notes) {
      wrap.appendChild(el('div', { class: 'rw-summary' }, el('b', {}, '改写诊断：'), card.notes));
    }

    card.versions.forEach((v, idx) => {
      const inUse = card.status === 'applied' && TU.normalize(v.text) === TU.normalize(card.current);
      const isRefining = card.refiningIdx === idx;
      const showDiff = !isChineseOnly && !!card.diffShown[idx];
      const dirClass = 'dir-' + (v.direction || 'executive');

      const canUndoThis = inUse && card.history.length > 0;
      let primaryLabel;
      if (canUndoThis) primaryLabel = '撤销替换';
      else if (inUse) primaryLabel = '已插入';
      else if (card.rwSource === 'chinese') primaryLabel = card.status === 'applied' ? '换成这版' : '插入邮件';
      else if (card.status === 'applied') primaryLabel = '换成这版';
      else if (card.rwSource === 'all') primaryLabel = '一键替换正文';
      else primaryLabel = '替换选中内容';

      const cardEl = el('div', { class: 'rw-card ' + dirClass + (inUse ? ' is-applied' : '') },
        el('div', { class: 'rw-card-top' },
          el('div', { class: 'rw-card-tags' },
            el('span', { class: 'dir-pill ' + dirClass }, v.label),
            inUse ? el('span', { class: 'chip ok' }, '✓ 已应用') : null,
            isRefining ? el('span', { class: 'muted small' }, el('span', { class: 'spinner' }), ' 微调中…') : null),
          !isChineseOnly
            ? el('button', {
              type: 'button',
              class: 'btn xs ghost',
              onclick: () => { card.diffShown[idx] = !card.diffShown[idx]; renderRewrite(); }
            }, showDiff ? '干净阅读' : '对比原文')
            : null),
        v.angle ? el('div', { class: 'rw-angle' }, v.angle) : null,
        showDiff
          ? el('div', { class: 'rw-text diff' }, diffNodes(card.original, v.text))
          : el('div', { class: 'rw-text' }, v.text),
        v.highlights && v.highlights.length
          ? el('div', { class: 'rw-highlights' }, v.highlights.map(h => el('span', { class: 'hl-tag' }, '✦ ' + h)))
          : null,
        (v.warnings || []).map(w => el('div', { class: 'warn' }, '⚠ ' + w)),
        el('div', { class: 'actions' },
          canUndoThis
            ? btn(primaryLabel, 'primary', () => undoCard(card), busy)
            : btn(primaryLabel, inUse ? '' : 'primary', () => applyRewrite(card, v.text), busy || inUse),
          btn('复制', 'ghost-outline', () => copyWithToast(v.text, '已复制「' + v.label + '」'))),
        el('div', { class: 'micro-bar' },
          el('span', { class: 'micro-lbl' }, '微调：'),
          AI.MICRO_REFINES.map(m => el('button', {
            type: 'button',
            class: 'micro-btn',
            disabled: busy ? true : null,
            onclick: () => refineVersion(card, idx, m)
          }, m.label))));

      wrap.appendChild(cardEl);
    });

    append(wrap, renderConfirm(card));

    wrap.appendChild(el('div', { class: 'rw-foot-actions' },
      el('div', { class: 'actions', style: 'margin-top:0' },
        btn('换一批全新写法', '', () => runRewrite(true), busy),
        card.status === 'applied' ? btn('撤销上一步', 'ghost', () => undoCard(card), busy) : null),
      card.busy ? el('span', { class: 'muted small' }, el('span', { class: 'spinner' }), ' 写入中…') : null));

    wrap.appendChild(el('details', { class: 'history' },
      el('summary', {}, card.rwSource === 'chinese' ? '查看输入的中文要点' : '查看改写前原文'),
      el('div', { class: 'rw-text mt' }, card.original),
      el('div', { class: 'actions' }, btn('复制原文', 'ghost', () => copyWithToast(card.original, '已复制原文')))));

    return wrap;
  }

  async function applyRewrite(card, text) {
    if (card.busy) return;
    if (!beginWrite()) return;
    card.busy = true;
    renderRewrite();
    try {
      const from = card.current;
      let r;
      if (card.rwSource === 'chinese') {
        if (card.status === 'applied' && card.current) {
          r = await host.replaceDraftBody(text, { allowFullBody: settings.replaceMode !== 'confirm' });
          if (!r.ok && r.reason === 'holistic_outlook_safe') r = await host.insertText(text);
        } else {
          r = await host.insertText(text);
        }
        if (r.ok) {
          if (r.entry) r.entry.cardId = card.id;
          if (r.entry) card.history.push({ from: r.entry.original, to: text, entry: r.entry });
          card.current = text;
          card.status = 'applied';
          markApplied(text);
          rebaseLive();
          updateUndo();
          toast('已写入邮件正文', 4000);
        } else if (!r.cancelled) {
          toast(reasonText(r.reason), 8000);
        }
        return;
      }

      if (card.rwSource === 'all') {
        r = await host.replaceDraftBody(text, { allowFullBody: settings.replaceMode !== 'confirm' });
      } else {
        if (card.status !== 'applied' && card.rwSource === 'selection') {
          let sel = '';
          try { sel = await host.getSelectedText(); } catch (e) { sel = ''; }
          if (sel.trim() && TU.normalize(sel) !== TU.normalize(from)) {
            const choice = await askInCard(card)('当前选中的文字和改写前原文不一致，仍用改写结果替换当前选中内容吗？', ['替换', '取消']);
            if (choice !== 0) return;
            await host.replaceSelection(text);
            r = { ok: true, method: 'selection', entry: host.pushUndo({ original: sel, replacement: text, method: 'selection' }) };
          }
        }
        if (!r) r = await replaceWithPolicy(from, text, askInCard(card));
      }

      if (r.cancelled) return;
      if (!r.ok) { toast(reasonText(r.reason), 9000); return; }
      if (r.entry) r.entry.cardId = card.id;
      card.history.push({ from: r.entry ? r.entry.original : from, to: text, entry: r.entry });
      card.current = text;
      card.ctx = r.ctx || null;
      card.status = 'applied';
      markApplied(text);
      rebaseLive();
      updateUndo();
      toast('已应用到邮件，不满意可随时撤销或切换其它专业方向。', 4500);
    } catch (e) {
      toast('替换失败：' + errText(e), 8000);
    } finally {
      endWrite();
      card.busy = false;
      renderRewrite();
    }
  }

  // ---------------------------------------------------------------------------
  // 浏览器写作台增强：示例草稿 + 实时选区与字数提示
  // ---------------------------------------------------------------------------
  function initStandaloneStudio() {
    const box = $('#saSamples');
    if (box) {
      clear(box);
      STANDALONE_SAMPLES.forEach(s => {
        box.appendChild(el('button', {
          type: 'button',
          class: 'sample-btn',
          onclick: () => {
            $('#saSubject').value = s.subject;
            $('#saEditor').value = s.body;
            $('#saContext').value = s.context || '';
            const ctxDetails = $('.sa-context');
            if (ctxDetails) ctxDetails.open = false;
            rwPrefs.scenario = s.scenario;
            rwPrefs.source = 'all';
            rwPrefs.wholeMode = 'holistic';
            rwPrefs.direction = 'multi';
            saveRwPrefs();
            $('#scenario').value = s.scenario;
            document.querySelectorAll('input[name="rwDir"]').forEach(r => { r.checked = r.value === 'multi'; });
            updateRewriteUI();
            updateStandaloneStats();
            rebaseLive();
            switchTab('rewrite');
            toast('已载入示例「' + s.label + '」，直接点右侧生成 3 个专业方向！', 3500);
          }
        }, s.label));
      });
    }
    const ed = $('#saEditor');
    if (ed) {
      ['input', 'select', 'keyup', 'mouseup'].forEach(ev => ed.addEventListener(ev, updateStandaloneStats));
      updateStandaloneStats();
    }
  }

  function updateStandaloneStats() {
    const ed = $('#saEditor');
    const stats = $('#saStats');
    const selBadge = $('#rwSelBadge');
    if (!ed) return;
    const val = ed.value || '';
    const words = (val.match(/[A-Za-z][A-Za-z'’-]*/g) || []).length;
    const cjk = (val.match(/[㐀-鿿豈-﫿]/g) || []).length;
    if (stats) stats.textContent = words ? (words + ' 英文词' + (cjk ? ' · ' + cjk + ' 中文' : '')) : (cjk ? cjk + ' 字' : '空白草稿');
    if (selBadge) {
      const sel = val.slice(ed.selectionStart, ed.selectionEnd).trim();
      if (sel) {
        const sw = (sel.match(/[A-Za-z][A-Za-z'’-]*/g) || []).length;
        selBadge.textContent = sw ? '已选中 ' + sw + ' 词' : '已选中 ' + sel.length + ' 字';
        selBadge.hidden = false;
      } else {
        selBadge.hidden = true;
      }
    }
  }

  // ---------------------------------------------------------------------------
  // 下载 Outlook 安装文件
  // ---------------------------------------------------------------------------
  function downloadManifest() {
    if (location.protocol !== 'https:') {
      toast('请从 https 网址（如 GitHub Pages）打开本页后再下载 Outlook 安装文件。', 8000);
      return;
    }
    let xml;
    try { xml = MANIFEST.buildManifest(new URL('.', location.href).href); } catch (e) { toast(e.message, 6000); return; }
    const url = URL.createObjectURL(new Blob([xml], { type: 'application/xml' }));
    const a = el('a', { href: url, download: 'mailpolish-manifest.xml' });
    document.body.appendChild(a);
    a.click();
    setTimeout(() => { URL.revokeObjectURL(url); a.remove(); }, 1500);
    toast('已下载 mailpolish-manifest.xml（v2.0）。', 6000);
  }

  // ---------------------------------------------------------------------------
  // 页面切换与启动
  // ---------------------------------------------------------------------------
  function switchTab(name) {
    if (['rewrite', 'live', 'full'].indexOf(name) < 0) name = 'rewrite';
    document.querySelectorAll('.tab').forEach(t => t.classList.toggle('active', t.dataset.tab === name));
    ['rewrite', 'live', 'full'].forEach(n => { $('#tab-' + n).hidden = n !== name; });
    store.set('tab', name);
  }

  function onItemChanged() {
    itemSeq += 1;
    cancelPendingAsks();
    host.reset();
    resetLive();
    clear($('#fullOverall'));
    fullCardIds.forEach(id => cards.delete(id));
    fullCardIds = [];
    clearRewriteResults();
    groups.full.confirm = null;
    rewriteNotice('');
    rerender();
    updateUndo();
    applyLiveToggle();
  }

  function bindEvents() {
    document.querySelectorAll('.tab').forEach(t => t.addEventListener('click', () => switchTab(t.dataset.tab)));
    $('#modelBadge').addEventListener('click', openSettings);
    $('#btnTheme').addEventListener('click', cycleTheme);
    $('#btnSettings').addEventListener('click', () => ($('#settingsView').hidden ? openSettings() : closeSettings()));
    $('#btnCloseSettings').addEventListener('click', closeSettings);
    $('#btnCloseSettingsTop').addEventListener('click', closeSettings);
    $('#btnSave').addEventListener('click', onSaveSettings);
    $('#btnTest').addEventListener('click', onTestConnection);
    $('#btnClearKey').addEventListener('click', onClearKey);
    $('#btnUseFlash').addEventListener('click', () => {
      $('#model').value = 'deepseek-flash';
      $('#customModel').value = '';
      $('#rewriteThinking').checked = true;
      updateFlashResetVisibility();
      toast('已选中 deepseek-flash（开启轻思考），点「保存设置」生效', 3500);
    });
    $('#model').addEventListener('change', updateFlashResetVisibility);
    $('#customModel').addEventListener('input', updateFlashResetVisibility);
    $('#btnShowKey').addEventListener('click', () => {
      const k = $('#apiKey');
      k.type = k.type === 'password' ? 'text' : 'password';
      $('#btnShowKey').textContent = k.type === 'password' ? '显示' : '隐藏';
    });
    $('#liveToggle').addEventListener('change', e => {
      settings.liveEnabled = !!e.target.checked;
      saveSettings();
      applyLiveToggle();
    });
    $('#btnFull').addEventListener('click', runFullCheck);
    $('#btnRewrite').addEventListener('click', () => runRewrite(false));
    $('#btnUndo').addEventListener('click', onUndo);
    $('#btnManifest').addEventListener('click', downloadManifest);
  }

  let booted = false;
  function boot(info) {
    if (booted) return;
    booted = true;
    const outlookType = window.Office && Office.HostType ? Office.HostType.Outlook : 'Outlook';
    inOutlook = !!(info && info.host === outlookType && Office.context && Office.context.mailbox);

    let partition = '';
    try { partition = inOutlook && Office.context.partitionKey ? Office.context.partitionKey : ''; } catch (e) { partition = ''; }
    store.init(partition);
    loadSettings();
    loadRwPrefs();
    applyTheme();
    renderModelBadge();

    if (inOutlook) {
      host = new HOSTS.OutlookHost();
      document.body.classList.add('outlook-mode');
      try {
        if (Office.EventType && Office.EventType.ItemChanged && Office.context.mailbox.addHandlerAsync) {
          Office.context.mailbox.addHandlerAsync(Office.EventType.ItemChanged, onItemChanged);
        }
      } catch (e) { /* 旧版本忽略 */ }
    } else {
      host = new HOSTS.StandaloneHost($('#saEditor'), $('#saContext'), $('#saSubject'));
      document.body.classList.add('standalone-mode');
      $('#standalone').hidden = false;
    }

    bindEvents();
    buildRewriteControls();
    if (!inOutlook) initStandaloneStudio();
    fillSettingsForm();
    renderUsage();
    updateUndo();
    switchTab(store.get('tab', 'rewrite'));
    maybeShowFlashUpgradeNotice();
    applyLiveToggle();
    rerender();
  }

  if (window.Office && typeof Office.onReady === 'function') {
    Office.onReady(info => boot(info));
    setTimeout(() => { if (!booted) boot(null); }, 10000);
  } else {
    boot(null);
  }
})();
