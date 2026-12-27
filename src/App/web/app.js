(() => {
  const ROW_BASE_HEIGHT = 68;
  const ROW_EXTRA_LINE_HEIGHT = 18;
  const OVERSCAN = 10;

  const ARMOR_CATEGORIES = [
    { key: 'all', label: 'All', tip: 'Show every armor leveled list in the active load order.' },
    { key: 'sets', label: 'Full sets', tip: 'Show lists that give a complete outfit with at most one piece per body slot.' },
    { key: 'heavy', label: 'Heavy', tip: 'Show lists that can give heavy armor.' },
    { key: 'light', label: 'Light', tip: 'Show lists that can give light armor.' },
    { key: 'clothing', label: 'Clothing', tip: 'Show lists that can give unarmored clothes or robes.' },
    { key: 'shields', label: 'Shields', tip: 'Show lists that can give shields.' },
    { key: 'jewelry', label: 'Jewelry', tip: 'Show lists that can give rings, amulets, or circlets.' },
    { key: 'enchanted', label: 'Enchanted', tip: 'Show lists that can give enchanted armor or clothing.' },
    { key: 'favorites', label: 'Favorites', tip: 'Show only lists you starred as favorites.' }
  ];

  const WEAPON_CATEGORIES = [
    { key: 'all', label: 'All', tip: 'Show every weapon and ammo leveled list.' },
    { key: 'sword', label: 'Swords', tip: 'Show lists containing one-handed swords.' },
    { key: 'axe', label: 'Axes', tip: 'Show lists containing one-handed war axes.' },
    { key: 'mace', label: 'Maces', tip: 'Show lists containing one-handed maces.' },
    { key: 'dagger', label: 'Daggers', tip: 'Show lists containing daggers.' },
    { key: 'greatsword', label: 'Greatswords', tip: 'Show lists containing two-handed greatswords.' },
    { key: 'battleaxe', label: 'Battleaxes', tip: 'Show lists containing two-handed battleaxes.' },
    { key: 'warhammer', label: 'Warhammers', tip: 'Show lists containing two-handed warhammers.' },
    { key: 'bow', label: 'Bows', tip: 'Show lists containing bows.' },
    { key: 'crossbow', label: 'Crossbows', tip: 'Show lists containing crossbows.' },
    { key: 'staff', label: 'Staves', tip: 'Show lists containing staves.' },
    { key: 'ammo', label: 'Ammo', tip: 'Show lists containing arrows or bolts.' },
    { key: 'other', label: 'Other', tip: 'Show lists with unlisted weapon animation types.' },
    { key: 'enchanted', label: 'Enchanted', tip: 'Show lists containing enchanted weapons.' },
    { key: 'favorites', label: 'Favorites', tip: 'Show only lists you starred as favorites.' }
  ];

  const ALL_DOMAIN_CATEGORIES = [
    { key: 'all', label: 'All', tip: 'Show all armor, weapon, ammo, and mixed leveled lists.' },
    { key: 'sets', label: 'Full sets', tip: 'Show lists containing complete outfit sets.' },
    { key: 'enchanted', label: 'Enchanted', tip: 'Show lists containing enchanted armor or weapons.' },
    { key: 'favorites', label: 'Favorites', tip: 'Show only lists you starred as favorites.' }
  ];

  const ITEM_CATEGORIES = [
    { key: 'All', label: 'All', tip: 'Show every playable armor, weapon, ammo, clothing, and jewelry item.' },
    { key: 'Weapons', label: 'Weapons', tip: 'Show swords, axes, maces, daggers, greatswords, battleaxes, warhammers, bows, crossbows, staves, and other weapons.' },
    { key: 'Ammo', label: 'Ammo', tip: 'Show arrows and bolts.' },
    { key: 'HeavyArmor', label: 'Heavy armor', tip: 'Show heavy armor pieces.' },
    { key: 'LightArmor', label: 'Light armor', tip: 'Show light armor pieces.' },
    { key: 'Clothing', label: 'Clothes', tip: 'Show unarmored clothes, robes, hats, hoods, and boots.' },
    { key: 'Shield', label: 'Shields', tip: 'Show shields.' },
    { key: 'Necklace', label: 'Necklaces', tip: 'Show necklaces and amulets.' },
    { key: 'Ring', label: 'Rings', tip: 'Show rings.' },
    { key: 'Circlet', label: 'Circlets', tip: 'Show circlets and crowns.' },
    { key: 'Enchanted', label: 'Enchanted', tip: 'Show enchanted items only.' },
    { key: 'Favorites', label: 'Favorites', tip: 'Show only items you starred as favorites.' }
  ];

  const WEAPON_VALUE_NOTE = ' Winning plugin value; game settings, perks, or runtime patchers can change it in game.';
  const LEVEL_TOOLTIP = 'What this list can give depends on level. Pick a range to see it.';

  const state = {
    viewMode: 'lists', // 'lists' | 'items'
    domain: 'all',     // 'all' | 'armor' | 'weapons'
    sources: [],
    lists: [],
    filtered: [],
    rowHeights: [],
    rowOffsets: [],
    totalRowsHeight: 0,
    category: 'all',
    search: '',
    searchFields: new Set(['editorId']),
    sortKey: 'name',
    sortDir: 'asc',
    selectedListKey: null,
    selectedLevel: null,
    history: [],
    historyPos: -1,
    detail: null,
    gridItems: [],
    selectedItemIdx: null,
    activeView: 'front',
    cardGender: {},
    enlargedOpen: false,
    enlargedView: 'front',
    cardMedia: {},
    cardViewDrawing: {},
    cardFailedViews: {},
    freshCardViews: new Set(),
    // Items view state
    singleItems: [],
    singleItemsLoaded: false,
    filteredItems: [],
    itemPlugins: [],
    itemCategory: 'All',
    itemPlugin: '',
    itemSearch: '',
    itemSearchFields: new Set(['name', 'editorId']),
    itemSortKey: 'name',
    itemSortDir: 'asc',
    selectedSingleItemKey: null,
    selectedSingleItemDetail: null,
    selectedSingleItemLists: [],
    singleItemView: 'front',
    singleItemGender: 'male',
    itemMedia: {},
    itemViewDrawing: {},
    itemFailedViews: {},
    itemEditOpen: false,
    appInfo: {},
    editOpen: false,
    firstStartCompleted: true,
    fsSelectedKind: 'mo2'
  };

  const BODY_SILHOUETTE_SVG = `<svg class="pic-silhouette" viewBox="0 0 80 180" fill="currentColor" aria-hidden="true">
    <circle cx="40" cy="20" r="13"/>
    <path d="M26 38 L54 38 C60 40 66 52 68 74 L63 96 L55 96 L54 70 L50 70 L52 114 L57 172 L45 172 L41 118 L39 118 L35 172 L23 172 L28 114 L30 70 L26 70 L25 96 L17 96 L12 74 C14 52 20 40 26 38 Z"/>
  </svg>`;

  const WEAPON_SILHOUETTE_SVG = `<svg class="pic-silhouette" viewBox="0 0 80 180" fill="currentColor" aria-hidden="true">
    <path d="M40 12 L48 34 L46 122 L60 122 L60 130 L45 130 L44 156 L49 164 L40 170 L31 164 L36 156 L35 130 L20 130 L20 122 L34 122 L32 34 Z"/>
  </svg>`;

  const NEUTRAL_ITEM_SILHOUETTE_SVG = `<svg class="pic-silhouette" viewBox="0 0 120 120" fill="none" stroke="currentColor" stroke-width="5" aria-hidden="true">
    <polygon points="60,12 104,60 60,108 16,60"/>
    <circle cx="60" cy="60" r="14"/>
  </svg>`;

  const NEUTRAL_ITEM_CATS = new Set(['Shield', 'Ring', 'Necklace', 'Circlet']);

  function isNeutralItemCategory(cat) {
    return NEUTRAL_ITEM_CATS.has(cat || '');
  }

  function resetAllSourceViewState() {
    state.lists = [];
    state.filtered = [];
    state.rowHeights = [];
    state.rowOffsets = [];
    state.totalRowsHeight = 0;
    state.cardMedia = {};
    state.cardViewDrawing = {};
    state.cardFailedViews = {};
    state.cardGender = {};
    state.detail = null;
    state.gridItems = [];
    state.selectedItemIdx = null;
    state.selectedListKey = null;
    state.editOpen = false;
    $('editPanel').classList.add('hidden');
    $('vtableViewport').scrollTop = 0;
    $('gridPane').scrollTop = 0;

    state.singleItems = [];
    state.singleItemsLoaded = false;
    state.filteredItems = [];
    state.itemPlugins = [];
    state.itemPlugin = '';
    state.itemNameCounts = new Map();
    state.itemMedia = {};
    state.itemViewDrawing = {};
    state.itemFailedViews = {};
    state.selectedSingleItemKey = null;
    state.selectedSingleItemDetail = null;
    state.selectedSingleItemLists = [];
    state.singleItemView = 'front';
    state.singleItemGender = 'male';
    state.itemEditOpen = false;
    $('itemEditPanel').classList.add('hidden');
    const pSel = $('itemsPluginFilter');
    if (pSel) {
      pSel.innerHTML = '<option value="">All plugins</option>';
      pSel.value = '';
    }
    const iVp = $('itemsViewport');
    if (iVp) iVp.scrollTop = 0;
  }

  function isWeaponCard(c) {
    return !!(c && (c.kind === 'Weapon' || c.kind === 'Ammo'));
  }

  const $ = (id) => document.getElementById(id);

  function post(type, payload = {}) {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage({ type, ...payload });
    }
  }

  function escapeHtml(s) {
    return String(s ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  function plural(n, singular, pluralWord) {
    return `${n} ${n === 1 ? singular : pluralWord}`;
  }

  function formatChanceParts(pct, isUseAll, entryCount = 1) {
    if (pct === null || pct === undefined) {
      return { primary: 'Unknown', secondary: '', tip: 'Drop chance uses an unresolved global value.' };
    }
    const num = Number(pct);
    const listedSuffix = entryCount === 2
      ? ' Listed twice, already counted in the chance.'
      : (entryCount > 2 ? ` Listed ${entryCount} times, already counted in the chance.` : '');

    if (isUseAll && num >= 99.95) {
      return {
        primary: 'Always',
        secondary: '',
        tip: `Guaranteed when this list is rolled.${listedSuffix}`
      };
    }
    if (num > 0 && num < 1) {
      return {
        primary: 'under 1%',
        secondary: '',
        tip: `Less than 1 time in 100.${listedSuffix}`
      };
    }
    const rounded = Math.round(num);
    const timesWord = rounded === 1 ? 'time' : 'times';
    let secondary = '';
    if (num >= 1 && num <= 25) {
      const oneIn = Math.max(4, Math.round(100 / num));
      secondary = `about 1 in ${oneIn}`;
    }
    return {
      primary: `${rounded}%`,
      secondary,
      tip: `About ${rounded} ${timesWord} in 100.${listedSuffix}`
    };
  }

  function fmtPlainPercent(v) {
    if (v === null || v === undefined) return 'Unknown';
    const num = Number(v);
    if (num > 0 && num < 1) return 'under 1%';
    return `${num.toFixed(num % 1 === 0 ? 0 : 1)}%`;
  }

  function fmtNum(v) {
    if (v === null || v === undefined) return '—';
    const num = Number(v);
    return `${num.toFixed(num % 1 === 0 ? 0 : 1)}`;
  }

  // ---- Shared forged-iron tooltip (mouse hover AND keyboard focus) ----
  let tipTarget = null;
  function showTooltipFor(el) {
    const tipText = el && el.dataset ? el.dataset.tip : '';
    const tipEl = $('llvTooltip');
    if (!tipText) {
      hideTooltip();
      return;
    }
    tipTarget = el;
    tipEl.textContent = tipText;
    tipEl.classList.remove('hidden');

    const rect = el.getBoundingClientRect();
    const tw = tipEl.offsetWidth || 220;
    const th = tipEl.offsetHeight || 36;
    let left = rect.left + Math.min(rect.width * 0.25, 24);
    let top = rect.bottom + 8;
    if (left + tw > window.innerWidth - 10) left = window.innerWidth - tw - 10;
    if (left < 10) left = 10;
    if (top + th > window.innerHeight - 10) top = Math.max(10, rect.top - th - 8);
    tipEl.style.left = `${Math.round(left)}px`;
    tipEl.style.top = `${Math.round(top)}px`;
  }

  function hideTooltip() {
    tipTarget = null;
    $('llvTooltip').classList.add('hidden');
  }

  document.addEventListener('pointerover', (e) => {
    const el = e.target.closest('[data-tip]');
    if (el) showTooltipFor(el);
    else if (tipTarget) hideTooltip();
  });
  document.addEventListener('pointerout', (e) => {
    const from = e.target.closest('[data-tip]');
    const to = e.relatedTarget && e.relatedTarget.closest ? e.relatedTarget.closest('[data-tip]') : null;
    if (from && from !== to) hideTooltip();
  });
  document.addEventListener('focusin', (e) => {
    const el = e.target.closest('[data-tip]');
    if (el) showTooltipFor(el);
  });
  document.addEventListener('focusout', (e) => {
    const el = e.target.closest('[data-tip]');
    if (el) hideTooltip();
  });

  function showBanner(text, autoHideMs = 0) {
    const el = $('statusBanner');
    if (!text) {
      el.classList.add('hidden');
      el.textContent = '';
      return;
    }
    el.textContent = text;
    el.classList.remove('hidden');
    clearTimeout(showBanner._t);
    if (autoHideMs > 0) showBanner._t = setTimeout(() => el.classList.add('hidden'), autoHideMs);
  }

  function showUsageWarning(message) {
    $('usageWarningText').textContent = message;
    $('usageWarningBar').classList.remove('hidden');
  }

  function renderFilterBar() {
    const viewSwitch = `<div class="seg-switch" role="group" aria-label="View mode">
      <button type="button" class="seg-btn ${state.viewMode === 'lists' ? 'active' : ''}" data-viewmode="lists" data-tip="Browse leveled lists (main view).">Leveled lists</button>
      <button type="button" class="seg-btn ${state.viewMode === 'items' ? 'active' : ''}" data-viewmode="items" data-tip="Browse single weapons, ammo, armor, clothes, and jewelry.">Items</button>
    </div>`;

    if (state.viewMode === 'items') {
      const chips = ITEM_CATEGORIES.map((c) =>
        `<button type="button" class="filter-chip ${c.key === state.itemCategory ? 'active' : ''}" data-icat="${c.key}" data-tip="${escapeHtml(c.tip)}">${escapeHtml(c.label)}</button>`
      ).join('');
      $('filterBar').innerHTML = `${viewSwitch}<span class="filter-divider" aria-hidden="true"></span>${chips}`;
      return;
    }

    const domainSwitch = `<div class="seg-switch" role="group" aria-label="List type">
      <button type="button" class="seg-btn ${state.domain === 'all' ? 'active' : ''}" data-domain="all" data-tip="Show armor, weapon, ammo, and mixed leveled lists.">All</button>
      <button type="button" class="seg-btn ${state.domain === 'armor' ? 'active' : ''}" data-domain="armor" data-tip="Show leveled lists containing armor, clothing, shields, or jewelry.">Armor</button>
      <button type="button" class="seg-btn ${state.domain === 'weapons' ? 'active' : ''}" data-domain="weapons" data-tip="Show leveled lists containing weapons or ammo.">Weapons</button>
    </div>`;

    const cats = state.domain === 'armor'
      ? ARMOR_CATEGORIES
      : (state.domain === 'weapons' ? WEAPON_CATEGORIES : ALL_DOMAIN_CATEGORIES);
    const chips = cats.map((c) =>
      `<button type="button" class="filter-chip ${c.key === state.category ? 'active' : ''}" data-cat="${c.key}" data-tip="${escapeHtml(c.tip)}">${escapeHtml(c.label)}</button>`
    ).join('');

    $('filterBar').innerHTML = `${viewSwitch}<span class="filter-divider" aria-hidden="true"></span>${domainSwitch}<span class="filter-divider" aria-hidden="true"></span>${chips}`;
  }

  function switchViewMode(mode) {
    state.viewMode = mode;
    const isItems = mode === 'items';
    document.querySelector('.workspace:not(#itemsWorkspace)').classList.toggle('hidden', isItems);
    $('itemsWorkspace').classList.toggle('hidden', !isItems);
    renderFilterBar();
    if (isItems && !state.singleItemsLoaded) {
      post('getItems');
    } else if (isItems) {
      applyItemFilters();
    } else {
      renderVirtualRows();
    }
  }

  function renderSearchFieldToggles() {
    document.querySelectorAll('#searchFieldsBar .sf-chip[data-sf]').forEach((btn) => {
      const k = btn.dataset.sf;
      const on = state.searchFields.has(k);
      btn.classList.toggle('active', on);
      btn.setAttribute('aria-pressed', on ? 'true' : 'false');
    });
  }

  function applyFilters(resetScroll = true) {
    const q = state.search.trim().toLowerCase();
    const cat = state.category;
    const sf = state.searchFields;

    state.filtered = state.lists.filter((l) => {
      if (state.domain === 'armor' && !l.hasArmor) return false;
      if (state.domain === 'weapons' && !l.hasWeapon && !l.hasAmmo) return false;

      if (cat === 'sets' && !l.isFullSetList && (l.fullSetCount || 0) === 0) return false;
      if (cat === 'heavy' && !l.hasHeavy) return false;
      if (cat === 'light' && !l.hasLight) return false;
      if (cat === 'clothing' && !l.hasClothing) return false;
      if (cat === 'shields' && !l.hasShield) return false;
      if (cat === 'jewelry' && !l.hasJewelry) return false;
      if (cat === 'enchanted' && !l.hasEnchanted) return false;
      if (cat === 'favorites' && !l.isFavorite) return false;
      if (state.domain === 'weapons' && cat !== 'all' && cat !== 'enchanted' && cat !== 'favorites') {
        const wcats = l.weaponCategories || [];
        if (!wcats.includes(cat)) return false;
      }

      l._matchHint = '';
      if (q) {
        let hit = false;
        let hint = '';

        if (sf.has('editorId') && (l.editorId || '').toLowerCase().includes(q)) {
          hit = true;
        }
        if (sf.has('alias')) {
          const aliasText = (l.customName || '').toLowerCase();
          if (aliasText && aliasText.includes(q)) {
            hit = true;
          }
        }
        if (sf.has('description')) {
          const descText = l.displayDescription || '';
          if (descText.toLowerCase().includes(q)) {
            hit = true;
            if (!hint) hint = `Description: ${descText}`;
          }
        }
        if (sf.has('plugin')) {
          if ((l.winningPlugin || '').toLowerCase().includes(q) || (l.originPlugin || '').toLowerCase().includes(q)) {
            hit = true;
          }
        }
        if (sf.has('armor')) {
          const names = l.searchableItemNames || l.searchableArmorNames || [];
          const matchedItem = names.find((a) => a.toLowerCase().includes(q));
          if (matchedItem) {
            hit = true;
            if (!hint) hint = `Item: ${matchedItem}`;
          }
        }

        if (!hit) return false;
        l._matchHint = hint;
      }
      return true;
    });

    const dir = state.sortDir === 'asc' ? 1 : -1;
    const key = state.sortKey;
    state.filtered.sort((a, b) => {
      const va = key === 'plugin' ? a.winningPlugin : a.displayName;
      const vb = key === 'plugin' ? b.winningPlugin : b.displayName;
      const cmp = va.localeCompare(vb, undefined, { sensitivity: 'base' });
      return cmp !== 0 ? cmp * dir : a.editorId.localeCompare(b.editorId);
    });

    $('matchCount').textContent = plural(state.filtered.length, 'list', 'lists');
    const emptyEl = $('emptyListsMsg');
    emptyEl.classList.toggle('hidden', state.filtered.length > 0);
    if (state.filtered.length === 0) {
      emptyEl.textContent = (state.category === 'favorites' && !state.search.trim())
        ? 'No favorites yet. Click the star on any list to add it here.'
        : 'No leveled list matches your search.';
    }
    document.querySelectorAll('.sort-btn').forEach((btn) => {
      const k = btn.dataset.sort;
      const active = k === state.sortKey;
      btn.classList.toggle('active', active);
      const arrow = btn.querySelector('.sort-arrow');
      if (arrow) arrow.textContent = active ? (state.sortDir === 'asc' ? ' ▲' : ' ▼') : '';
    });
    state.rowHeights = new Array(state.filtered.length);
    state.rowOffsets = new Array(state.filtered.length);
    let offsetAcc = 0;
    for (let i = 0; i < state.filtered.length; i++) {
      const l = state.filtered[i];
      const hasAlias = Boolean(l.customName && l.defaultName && l.customName !== l.defaultName);
      const hasHint = Boolean(l._matchHint);
      const h = ROW_BASE_HEIGHT + (hasAlias ? ROW_EXTRA_LINE_HEIGHT : 0) + (hasHint ? ROW_EXTRA_LINE_HEIGHT : 0);
      state.rowOffsets[i] = offsetAcc;
      state.rowHeights[i] = h;
      offsetAcc += h;
    }
    state.totalRowsHeight = offsetAcc;

    if (resetScroll) {
      $('vtableViewport').scrollTop = 0;
    }

    // If the active filter/search hides the currently selected leveled list, select the first match or show empty state.
    if (state.selectedListKey && !state.filtered.some((l) => l.formKeyString === state.selectedListKey)) {
      if (state.filtered.length > 0 && resetScroll) {
        navigateTo(state.filtered[0].formKeyString, false);
        return;
      } else {
        state.selectedListKey = null;
        state.detail = null;
        state.gridItems = [];
        state.selectedItemIdx = null;
        renderDetail();
      }
    }

    renderVirtualRows();
  }

  function findFirstRowAtOffset(targetY) {
    const offsets = state.rowOffsets;
    const heights = state.rowHeights;
    let lo = 0;
    let hi = offsets.length - 1;
    while (lo < hi) {
      const mid = (lo + hi) >> 1;
      if (offsets[mid] + heights[mid] < targetY) lo = mid + 1;
      else hi = mid;
    }
    return lo;
  }

  function renderVirtualRows() {
    const vp = $('vtableViewport');
    const spacer = $('vtableSpacer');
    const box = $('vtableRows');
    const total = state.filtered.length;
    spacer.style.height = `${state.totalRowsHeight}px`;

    if (total === 0) {
      box.innerHTML = '';
      return;
    }

    const scrollTop = vp.scrollTop;
    const viewH = vp.clientHeight || 600;
    const viewBottom = scrollTop + viewH;
    const firstVis = findFirstRowAtOffset(scrollTop);
    const start = Math.max(0, firstVis - OVERSCAN);
    let lastVis = firstVis;
    while (lastVis < total - 1 && state.rowOffsets[lastVis] < viewBottom) {
      lastVis++;
    }
    const end = Math.min(total - 1, lastVis + OVERSCAN);

    let html = '';
    for (let i = start; i <= end; i++) {
      const l = state.filtered[i];
      const on = l.formKeyString === state.selectedListKey;
      const top = state.rowOffsets[i];
      const rowH = state.rowHeights[i];
      const hasAlias = Boolean(l.customName && l.defaultName && l.customName !== l.defaultName);
      const fullSetTag = l.isFullSetList
        ? '<span class="full-set-pill" tabindex="0" data-tip="Complete outfit with at most one piece per body slot.">Full set</span>'
        : '';
      const rowTip = `Open ${l.displayName} (${l.winningPlugin}).`;
      const origLine = hasAlias
        ? `<div class="row-original">${escapeHtml(l.defaultName)}</div>`
        : '';
      const subText = hasAlias || (l.editorId && l.editorId !== l.displayName)
        ? `${l.winningPlugin} · ${l.editorId || l.formKeyString}`
        : `${l.winningPlugin}`;
      const hintLine = l._matchHint
        ? `<div class="row-match-hint">${escapeHtml(l._matchHint)}</div>`
        : '';
      html += `<div class="vrow ${on ? 'active' : ''}" style="top:${top}px;height:${rowH}px" data-key="${escapeHtml(l.formKeyString)}">
        <button type="button" class="row-star ${l.isFavorite ? 'on' : ''}" data-fav-key="${escapeHtml(l.formKeyString)}" aria-label="Favorite ${escapeHtml(l.displayName)}" data-tip="${l.isFavorite ? 'Remove from Favorites.' : 'Add to Favorites.'}">${l.isFavorite ? '★' : '☆'}</button>
        <button type="button" class="row-select-btn" role="option" aria-selected="${on ? 'true' : 'false'}" data-select-list-key="${escapeHtml(l.formKeyString)}" data-tip="${escapeHtml(rowTip)}">
          <div class="row-main">
            <div class="row-top">
              <span class="row-name">${escapeHtml(l.displayName)}</span>
              ${fullSetTag}
            </div>
            ${origLine}
            <div class="row-sub">${escapeHtml(subText)}</div>
            ${hintLine}
          </div>
        </button>
      </div>`;
    }
    box.innerHTML = html;
  }

  function scrollToListKey(formKey) {
    const idx = state.filtered.findIndex((l) => l.formKeyString === formKey);
    if (idx < 0) return;
    const vp = $('vtableViewport');
    const rowTop = state.rowOffsets[idx];
    const rowBot = rowTop + state.rowHeights[idx];
    if (rowTop < vp.scrollTop) vp.scrollTop = rowTop;
    else if (rowBot > vp.scrollTop + vp.clientHeight) vp.scrollTop = rowBot - vp.clientHeight;
    if (resetScroll) {
      $('vtableViewport').scrollTop = 0;
    }

    // If the active filter/search hides the currently selected leveled list, select the first match or show empty state.
    if (state.selectedListKey && !state.filtered.some((l) => l.formKeyString === state.selectedListKey)) {
      if (state.filtered.length > 0 && resetScroll) {
        navigateTo(state.filtered[0].formKeyString, false);
        return;
      } else {
        state.selectedListKey = null;
        state.detail = null;
        state.gridItems = [];
        state.selectedItemIdx = null;
        renderDetail();
      }
    }

    renderVirtualRows();
  }

  function navigateTo(formKey, pushHistory = true, explicitLevel = null) {
    if (!formKey) return;
    if (pushHistory && state.history[state.historyPos] !== formKey) {
      state.history = state.history.slice(0, state.historyPos + 1);
      state.history.push(formKey);
      state.historyPos = state.history.length - 1;
    }
    state.selectedListKey = formKey;
    state.selectedLevel = explicitLevel;
    state.selectedItemIdx = null;
    state.activeView = 'front';
    state.editOpen = false;
    $('editPanel').classList.add('hidden');
    $('backBtn').disabled = state.historyPos <= 0;
    $('backBtn').dataset.tip = state.historyPos <= 0
      ? 'No previous list in history yet.'
      : 'Return to the previous list you opened.';
    $('gridPane').scrollTop = 0;
    renderVirtualRows();
    const payload = { formKey };
    if (explicitLevel !== null && explicitLevel !== undefined) payload.level = explicitLevel;
    post('selectList', payload);
  }

  function stepHistory(delta) {
    const next = state.historyPos + delta;
    if (next < 0 || next >= state.history.length) return;
    state.historyPos = next;
    const targetKey = state.history[next];
    navigateTo(targetKey, false);
    scrollToListKey(targetKey);
  }

  function stepRow(delta) {
    if (state.filtered.length === 0) return;
    const idx = state.filtered.findIndex((l) => l.formKeyString === state.selectedListKey);
    const nextIdx = idx < 0 ? 0 : Math.max(0, Math.min(state.filtered.length - 1, idx + delta));
    const key = state.filtered[nextIdx].formKeyString;
    navigateTo(key, true);
    scrollToListKey(key);
  }

  function buildGridItems(detail) {
    const items = [];
    const cardsById = new Map((detail.cards || []).map((c) => [c.cardId, c]));
    const consumed = new Set();
    const excludedNames = new Set((detail.notAtThisLevel || []).map((n) => `${n.name}|${n.editorId}`.toLowerCase()));

    for (const lk of (detail.linkedLists || [])) {
      const setCard = lk.setCardId ? cardsById.get(lk.setCardId) : null;
      if (setCard) consumed.add(setCard.cardId);
      const key = `${lk.displayName}|${lk.editorId || ''}`.toLowerCase();
      if (lk.dropChancePercent === 0 && excludedNames.has(key)) continue;
      const moreText = lk.fullSetCount > 1 && !lk.isFullSet ? `+${lk.fullSetCount - 1} more` : '';
      const previewIsWeapon = !!(lk.previewIsWeapon || ((lk.weaponCount > 0 || lk.ammoCount > 0) && !lk.armorCount));
      items.push({
        isLinked: true,
        linked: lk,
        card: setCard || null,
        previewCardId: lk.setCardId || lk.previewCardId || null,
        previewIsWeapon,
        name: lk.displayName,
        editorId: lk.editorId || lk.formKeyString,
        entryCount: lk.entryCount || 1,
        maxItemCount: lk.maxItemCount || 1,
        dropChance: lk.dropChancePercent,
        moreText
      });
    }

    for (const c of (detail.cards || [])) {
      if (consumed.has(c.cardId)) continue;
      const key = `${c.name}|${c.editorId || ''}`.toLowerCase();
      if (c.dropChancePercent === 0 && excludedNames.has(key)) continue;
      items.push({
        isLinked: false,
        linked: null,
        card: c,
        previewCardId: c.cardId,
        name: c.name,
        editorId: c.editorId || c.baseFormKeyString,
        entryCount: c.entryCount || 1,
        maxItemCount: c.maxItemCount || 1,
        dropChance: c.dropChancePercent,
        moreText: ''
      });
    }

    const nameCounts = new Map();
    for (const it of items) {
      const key = it.name.toLowerCase();
      nameCounts.set(key, (nameCounts.get(key) || 0) + 1);
    }
    for (const it of items) {
      it.showEditorId = (nameCounts.get(it.name.toLowerCase()) || 0) > 1;
    }

    items.sort((a, b) => {
      const ca = a.dropChance ?? -1;
      const cb = b.dropChance ?? -1;
      if (cb !== ca) return cb - ca;
      return a.name.localeCompare(b.name, undefined, { sensitivity: 'base' });
    });

    return items;
  }

  function getCardGender(cardId) {
    return (cardId && state.cardGender[cardId]) || 'male';
  }

  function viewKeyFor(gender, angle) {
    return gender === 'female' ? `female_${angle}` : angle;
  }

  function setCardGender(cardId, gender, requestAllAngles = false) {
    if (!cardId) return;
    state.cardGender[cardId] = gender;
    const angles = requestAllAngles ? ['front', 'side', 'back'] : ['front'];
    const m = state.cardMedia[cardId];
    const missing = angles
      .map((a) => viewKeyFor(gender, a))
      .filter((vk) => !m || !m.views || !m.views[vk]);
    if (missing.length > 0) {
      post('requestViews', { cardId, views: missing });
    }
    renderGrid();
    renderDetailsPanel();
    if (state.enlargedOpen) renderEnlargedModal();
  }

  function renderPicture(cardId, viewName, altText, showRetry = false, isWeap = false, isNeutral = false) {
    const sil = isWeap ? WEAPON_SILHOUETTE_SVG : (isNeutral ? NEUTRAL_ITEM_SILHOUETTE_SVG : BODY_SILHOUETTE_SVG);
    if (!cardId) {
      return `<div class="pic-state">${sil}<span class="pic-label">No preview</span></div>`;
    }
    const m = state.cardMedia[cardId];
    const drawingSet = state.cardViewDrawing[cardId];
    const viewDrawing = drawingSet && drawingSet.has(viewName);
    const failedMap = state.cardFailedViews[cardId];
    const viewFailReason = failedMap && failedMap[viewName];

    if (m && m.views && m.views[viewName]) {
      const key = `${cardId}|${viewName}`;
      const fadeCls = state.freshCardViews.has(key) ? 'img-fade-in' : '';
      return `<img class="${fadeCls}" src="${escapeHtml(m.views[viewName])}" alt="${escapeHtml(altText)}">`;
    }
    if (m && (m.status === 'placeholder' || m.reason === 'No visible weapon model' || viewFailReason === 'No visible weapon model')) {
      return `<div class="pic-state placeholder"><span class="pic-label">No visible weapon model</span></div>`;
    }
    if (viewFailReason || (m && m.status === 'failed' && !failedMap)) {
      const reason = viewFailReason || m.reason || 'Geometry or texture error.';
      const btn = showRetry
        ? `<button type="button" class="ctrl-btn" data-retry-card="${escapeHtml(cardId)}" data-retry-view="${escapeHtml(viewName)}" data-tip="Try drawing this picture again.">Try again</button>`
        : '';
      const heading = isWeap ? "Couldn't draw this weapon" : "Couldn't draw this armor";
      return `<div class="pic-state failed"><span class="pic-label">${heading}</span><span class="pic-reason">${escapeHtml(reason)}</span>${btn}</div>`;
    }
    if (viewDrawing || (m && m.status === 'drawing' && viewName === 'front')) {
      return `<div class="pic-state drawing">${sil}<span class="pic-label">Drawing…</span></div>`;
    }
    return `<div class="pic-state">${sil}<span class="pic-label">Waiting</span></div>`;
  }

  function renderLevelControls(detail) {
    const bar = $('levelBar');
    const ranges = detail.levelRanges || [];
    if (ranges.length <= 1) {
      bar.classList.add('hidden');
      return;
    }

    bar.classList.remove('hidden');
    const activeLv = detail.playerLevel;
    const btnWrap = $('levelButtonsWrap');
    const sel = $('levelRangeSelect');

    if (ranges.length <= 6) {
      sel.classList.add('hidden');
      btnWrap.classList.remove('hidden');
      btnWrap.innerHTML = ranges.map((r) => {
        const isCurrent = activeLv >= r.minLevel && (r.maxLevel === null || activeLv <= r.maxLevel);
        return `<button type="button" class="level-btn ${isCurrent ? 'active' : ''}" data-level="${r.sampleLevel}" data-tip="${escapeHtml(LEVEL_TOOLTIP)}">${escapeHtml(r.label)}</button>`;
      }).join('');
    } else {
      btnWrap.classList.add('hidden');
      sel.classList.remove('hidden');
      sel.innerHTML = ranges.map((r) => {
        const isCurrent = activeLv >= r.minLevel && (r.maxLevel === null || activeLv <= r.maxLevel);
        return `<option value="${r.sampleLevel}" ${isCurrent ? 'selected' : ''}>${escapeHtml(r.label)}</option>`;
      }).join('');
    }
  }

  function renderDetail() {
    const d = state.detail;
    if (!d) {
      $('welcomeState').classList.remove('hidden');
      $('detailView').classList.add('hidden');
      return;
    }

    $('welcomeState').classList.add('hidden');
    $('detailView').classList.remove('hidden');

    const s = d.summary;
    $('detailTitle').textContent = s.displayName;
    const origEl = $('detailOriginalName');
    if (s.customName && s.defaultName && s.customName !== s.defaultName) {
      origEl.textContent = `Original: ${s.defaultName}`;
      origEl.classList.remove('hidden');
    } else {
      origEl.classList.add('hidden');
      origEl.textContent = '';
    }
    $('favHeaderBtn').textContent = s.isFavorite ? '★' : '☆';
    $('favHeaderBtn').classList.toggle('on', !!s.isFavorite);
    $('favHeaderBtn').dataset.tip = s.isFavorite ? 'Remove this list from Favorites.' : 'Add this list to Favorites.';
    $('detailFullSetTag').classList.toggle('hidden', !s.isFullSetList);
    $('detailMetaText').textContent = `${s.winningPlugin} · ${s.editorId || s.formKeyString} · ${s.formKeyString}`;

    const ch = $('detailChangedBy');
    if (s.changedBy) {
      ch.textContent = `Changed by ${s.changedBy}`;
      ch.classList.remove('hidden');
    } else {
      ch.classList.add('hidden');
    }

    const desc = $('detailDesc');
    if (s.displayDescription) {
      desc.textContent = s.displayDescription;
      desc.classList.remove('hidden');
    } else {
      desc.classList.add('hidden');
    }

    const setCount = state.gridItems.filter((it) => it.card && it.card.kind === 'FullSet').length;
    const armorCount = state.gridItems.filter((it) => it.card && it.card.kind === 'SinglePiece').length;
    const weaponCount = state.gridItems.filter((it) => it.card && it.card.kind === 'Weapon').length;
    const ammoCount = state.gridItems.filter((it) => it.card && it.card.kind === 'Ammo').length;
    const weaponLinkCount = state.gridItems.filter((it) => it.isLinked && !it.card && it.linked && (it.linked.weaponCount > 0 || it.linked.ammoCount > 0)).length;
    const linkOnlyCount = state.gridItems.filter((it) => it.isLinked && !it.card && !(it.linked && (it.linked.weaponCount > 0 || it.linked.ammoCount > 0))).length;
    const parts = [];
    if (setCount > 0) parts.push(plural(setCount, 'full set', 'full sets'));
    if (armorCount > 0) parts.push(plural(armorCount, 'armor', 'armors'));
    if (weaponCount > 0) parts.push(plural(weaponCount, 'weapon', 'weapons'));
    if (ammoCount > 0) parts.push(`${ammoCount} ammo`);
    if (weaponLinkCount > 0) parts.push(plural(weaponLinkCount, 'weapon list', 'weapon lists'));
    if (linkOnlyCount > 0) parts.push(plural(linkOnlyCount, 'list', 'lists'));
    $('detailCount').textContent = parts.join(' · ') || '0 items';

    renderLevelControls(d);

    const multiNote = $('multiPickNote');
    if (d.picksMultipleTimesNote) {
      multiNote.textContent = d.picksMultipleTimesNote;
      multiNote.classList.remove('hidden');
    } else {
      multiNote.classList.add('hidden');
    }

    const hiddenNote = $('hiddenNonArmorNote');
    if (d.hiddenNonArmorNote) {
      hiddenNote.textContent = d.hiddenNonArmorNote;
      hiddenNote.classList.remove('hidden');
    } else {
      hiddenNote.classList.add('hidden');
    }

    const emptyBox = $('emptyAtLevelMsg');
    if (d.emptyAtThisLevelMessage) {
      emptyBox.textContent = d.emptyAtThisLevelMessage;
      emptyBox.classList.remove('hidden');
    } else {
      emptyBox.classList.add('hidden');
    }

    // Closed collapsible section below the grid for excluded items
    const excluded = d.notAtThisLevel || [];
    const exSection = $('notAtLevelSection');
    if (excluded.length > 0) {
      $('notAtLevelCount').textContent = String(excluded.length);
      $('notAtLevelList').innerHTML = excluded.map((ex) =>
        `<div class="not-at-level-row">
          <span class="not-at-level-name">${escapeHtml(ex.name)}</span>
          <span class="not-at-level-reason">${escapeHtml(ex.reason)}</span>
        </div>`
      ).join('');
      exSection.classList.remove('hidden');
    } else {
      exSection.classList.add('hidden');
    }

    renderGrid();
    renderDetailsPanel();
    if (state.enlargedOpen) renderEnlargedModal();
  }

  function buildEnchantmentsHtml(c, isSet) {
    if (!c) return '';
    if (!isSet && c.enchantedVariants && c.enchantedVariants.length > 0) {
      return `<h3>Enchantments (${c.enchantedVariants.length})</h3>` + c.enchantedVariants.map((v) =>
        `<div class="piece-card">
          <div class="piece-card-top"><span>${escapeHtml(v.name)}</span><span>${escapeHtml(fmtPlainPercent(v.dropChancePercent))}</span></div>
          <div class="piece-card-sub">${v.effects.map((e) => escapeHtml(e.description || e.name)).join('; ')}</div>
        </div>`
      ).join('');
    }
    if (isSet && c.setPieces && c.setPieces.some((p) => p.enchantedVariants && p.enchantedVariants.length > 0)) {
      let html = `<h3>Enchantments — ${escapeHtml(c.setEnchantedSummary || 'Possible')}</h3>`;
      for (const p of c.setPieces) {
        if (!p.enchantedVariants || p.enchantedVariants.length === 0) continue;
        html += `<div class="piece-card">
          <div class="piece-card-top"><span>${escapeHtml(p.slotLabel)} — ${escapeHtml(p.name)}</span><span>${escapeHtml(p.chanceBreakdownText)}</span></div>
          <ul class="piece-ench-list">${p.enchantedVariants.map((v) =>
            `<li><strong>${escapeHtml(v.name)}</strong> (${escapeHtml(fmtPlainPercent(v.dropChancePercent))})${v.effects?.length ? ': ' + v.effects.map((e) => escapeHtml(e.description || e.name)).join('; ') : ''}</li>`
          ).join('')}</ul>
        </div>`;
      }
      return html;
    }
    return '';
  }

  function openEnlargedModal() {
    const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
    if (!item) return;
    state.enlargedOpen = true;
    state.enlargedView = state.activeView || 'front';
    const c = item.card;
    const isSet = c && c.kind === 'FullSet';
    const isWeap = isWeaponCard(c);
    const gender = isWeap ? 'male' : getCardGender(item.previewCardId);
    if (isSet && item.previewCardId) {
      const m = state.cardMedia[item.previewCardId];
      const missing = ['front', 'side', 'back']
        .map((a) => viewKeyFor(gender, a))
        .filter((vk) => !m || !m.views || !m.views[vk]);
      if (missing.length > 0) {
        post('requestViews', { cardId: item.previewCardId, views: missing });
      }
    }
    renderEnlargedModal();
    $('enlargedModal').classList.remove('hidden');
  }

  function renderEnlargedModal() {
    const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
    if (!item || !state.enlargedOpen) {
      $('enlargedModal').classList.add('hidden');
      return;
    }

    const c = item.card;
    const lk = item.linked;
    const isSet = c && c.kind === 'FullSet';
    const isWeap = isWeaponCard(c) || (!!lk && !lk.armorCount && (lk.weaponCount > 0 || lk.ammoCount > 0));
    const isShieldOrJewelry = !!(c && (c.isJewelry || c.isShield)) || (!!lk && lk.hasGenderedArmor === false && !isWeap);
    $('enlargedTitle').textContent = item.name;
    const subParts = [];
    if (c) subParts.push(c.armorType, c.slotSummary, c.winningPlugin);
    else if (lk) subParts.push(lk.editorId, plural(lk.armorCount, 'armor', 'armors'));
    $('enlargedSubtitle').textContent = subParts.filter(Boolean).join(' · ');
    const gender = isWeap ? 'male' : getCardGender(item.previewCardId);
    const hasFemale = !isWeap && !isShieldOrJewelry && (!c || c.hasFemaleModel !== false);
    const gBar = $('enlargedGenderButtons');
    gBar.classList.toggle('hidden', isWeap || isShieldOrJewelry || (!isSet && !(c && c.kind === 'SinglePiece')));
    gBar.querySelectorAll('[data-enlarged-gender]').forEach((b) => {
      const g = b.dataset.enlargedGender;
      b.classList.toggle('active', g === gender);
      if (g === 'female') {
        b.disabled = !hasFemale;
        b.dataset.tip = hasFemale ? 'Draw and show the female model and textures.' : (c?.femaleModelNote || 'This item has no female model.');
      }
    });

    const tabs = $('enlargedTabs');
    tabs.classList.toggle('hidden', !isSet && !isWeap);
    tabs.classList.toggle('is-fullset', !!isSet || !!isWeap);
    const enSideBtn = $('enlargedSideBtn');
    if (enSideBtn) enSideBtn.classList.toggle('hidden', isWeap);
    tabs.querySelectorAll('[data-enlarged-view]').forEach((b) => {
      b.classList.toggle('active', b.dataset.enlargedView === state.enlargedView);
    });

    const grid = $('enlargedViewsGrid');
    grid.classList.toggle('single-view', !isSet && !isWeap);
    if (isSet) {
      const angles = [
        { key: 'front', label: 'Front' },
        { key: 'side', label: 'Side' },
        { key: 'back', label: 'Back' }
      ];
      grid.innerHTML = angles.map((a) => {
        const vk = viewKeyFor(gender, a.key);
        return `<div class="enlarged-view-cell ${a.key === state.enlargedView ? 'is-active-tab' : ''}">
          <div class="enlarged-view-label">${a.label} (${gender === 'female' ? 'Female' : 'Male'})</div>
          <div class="enlarged-frame">${renderPicture(item.previewCardId, vk, `${item.name} — ${a.label}`, true, false)}</div>
        </div>`;
      }).join('');
    } else if (isWeap) {
      const angles = [
        { key: 'front', label: 'Front' },
        { key: 'back', label: 'Back' }
      ];
      grid.innerHTML = angles.map((a) =>
        `<div class="enlarged-view-cell ${a.key === state.enlargedView ? 'is-active-tab' : ''}">
          <div class="enlarged-view-label">${a.label}</div>
          <div class="enlarged-frame">${renderPicture(item.previewCardId, a.key, `${item.name} — ${a.label}`, true, true)}</div>
        </div>`
      ).join('');
    } else {
      const vk = viewKeyFor(gender, 'front');
      const isJewelry = !!(c && c.isJewelry);
      grid.innerHTML = `<div class="enlarged-view-cell is-active-tab">
        <div class="enlarged-frame ${isJewelry ? 'is-jewelry' : ''}">${renderPicture(item.previewCardId, vk, item.name, true, false, isShieldOrJewelry)}</div>
      </div>`;
    }

    const missEl = $('enlargedMissingLabel');
    if (c && c.missingSlotsLabel) {
      missEl.textContent = c.missingSlotsLabel;
      missEl.classList.remove('hidden');
    } else {
      missEl.classList.add('hidden');
    }

    $('enlargedStats').innerHTML = $('detailsStats').innerHTML;

    const enchSec = $('enlargedEnchSection');
    const enchHtml = buildEnchantmentsHtml(c, isSet);
    if (enchHtml) {
      enchSec.innerHTML = enchHtml;
      enchSec.classList.remove('hidden');
    } else {
      enchSec.classList.add('hidden');
    }

    const piecesSec = $('enlargedPiecesSection');
    if (c && c.setPieces && c.setPieces.length > 0 && !enchHtml) {
      piecesSec.innerHTML = $('detailsPieces').innerHTML;
      piecesSec.classList.remove('hidden');
    } else {
      piecesSec.classList.add('hidden');
    }
  }

  function openFirstStartModal() {
    $('firstStartStep1').classList.remove('hidden');
    $('firstStartStep2').classList.add('hidden');
    $('firstStartModal').classList.remove('hidden');
  }

  function populateFirstStartSources(kind) {
    state.fsSelectedKind = kind;
    const sel = $('fsSourceSelect');
    const matching = (state.sources || []).filter((s) =>
      kind === 'mo2' ? String(s.kind || '').toLowerCase() === 'mo2' : String(s.kind || '').toLowerCase() !== 'mo2'
    );
    const list = matching.length > 0 ? matching : (state.sources || []);
    sel.innerHTML = list.length > 0
      ? list.map((s) => `<option value="${escapeHtml(s.id)}">${escapeHtml(s.label)}</option>`).join('')
      : `<option value="">No folder detected — click Browse</option>`;
    $('fsStep2Prompt').textContent = kind === 'mo2'
      ? 'Confirm your Mod Organizer 2 profile (strictly read-only):'
      : 'Confirm your Skyrim Special Edition folder (strictly read-only):';
    $('firstStartStep1').classList.add('hidden');
    $('firstStartStep2').classList.remove('hidden');
  }

  function renderGrid() {
    const grid = $('itemsGrid');
    const isUseAll = !!(state.detail && state.detail.summary && state.detail.summary.isUseAll);

    grid.innerHTML = state.gridItems.map((it, idx) => {
      const sel = idx === state.selectedItemIdx;
      const chance = formatChanceParts(it.dropChance, isUseAll, it.entryCount);
      const countBadge = it.entryCount >= 2
        ? `<span class="card-badge-count" tabindex="0" data-tip="Appears ${it.entryCount} times in this list; already counted in the percentage.">x${it.entryCount}</span>`
        : '';
      const moreBadge = it.moreText
        ? `<span class="card-badge-more" tabindex="0" data-tip="This linked list contains additional full sets. Click and choose Open this list to see them.">${escapeHtml(it.moreText)}</span>`
        : '';
      const edidLine = it.showEditorId ? `<div class="card-edid">${escapeHtml(it.editorId)}</div>` : '';
      const missingLine = it.card && it.card.missingSlotsLabel
        ? `<div class="card-missing">${escapeHtml(it.card.missingSlotsLabel)}</div>`
        : '';
      const qtySpan = it.maxItemCount > 1
        ? `<span data-tip="Maximum number of items dropped by one entry.">Qty ${it.maxItemCount}</span>`
        : '';
      const inNSpan = chance.secondary ? `<span class="card-in-n">${escapeHtml(chance.secondary)}</span>` : '';
      const barPct = Math.max(0, Math.min(100, Number(it.dropChance || 0)));

      const isSet = it.card && it.card.kind === 'FullSet';
      const isWeap = isWeaponCard(it.card) || !!it.previewIsWeapon;
      const isJewelry = !!(it.card && it.card.isJewelry);
      const isShieldOrJewelry = !!(it.card && (it.card.isJewelry || it.card.isShield)) || (!!it.linked && it.linked.hasGenderedArmor === false && !isWeap);
      const gender = isWeap ? 'male' : getCardGender(it.previewCardId);
      const hasFemale = !isWeap && !isShieldOrJewelry && (!it.card || it.card.hasFemaleModel !== false);
      const frontViewKey = isWeap ? 'front' : viewKeyFor(gender, 'front');
      const genderToggle = it.previewCardId && isSet && !isWeap && !isShieldOrJewelry
        ? `<div class="card-gender-toggle" role="group" aria-label="Character model">
            <button type="button" class="card-gender-btn ${gender === 'male' ? 'active' : ''}" data-card-gender="male" data-card-id="${escapeHtml(it.previewCardId)}" data-tip="Show male model and textures.">M</button>
            <button type="button" class="card-gender-btn ${gender === 'female' ? 'active' : ''}" data-card-gender="female" data-card-id="${escapeHtml(it.previewCardId)}" ${hasFemale ? '' : 'disabled'} data-tip="${escapeHtml(hasFemale ? 'Draw and show female model and textures.' : (it.card?.femaleModelNote || 'No female model.'))}">F</button>
          </div>`
        : '';
      const femaleNoteLine = !isWeap && !isShieldOrJewelry && it.card && it.card.femaleModelNote
        ? `<div class="card-female-note">${escapeHtml(it.card.femaleModelNote)}</div>`
        : '';

      return `<div role="button" tabindex="0" class="item-card ${sel ? 'selected' : ''}" data-item-idx="${idx}" data-card-id="${escapeHtml(it.previewCardId || '')}" data-tip="Inspect details and stats for ${escapeHtml(it.name)}.">
        <div class="card-media ${isJewelry ? 'is-jewelry' : ''}">
          ${renderPicture(it.previewCardId, frontViewKey, it.name, true, isWeap, isShieldOrJewelry)}
          ${moreBadge}
          ${countBadge}
          ${genderToggle}
        </div>
        <div class="card-body">
          <div class="card-name">${escapeHtml(it.name)}</div>
          ${edidLine}
          ${missingLine}
          ${femaleNoteLine}
          <div class="card-meta-row">
            <span class="card-chance-wrap" tabindex="0" data-tip="${escapeHtml(chance.tip)}">
              <span class="card-chance">${escapeHtml(chance.primary)}</span>
              ${inNSpan}
            </span>
            ${qtySpan}
          </div>
          <div class="chance-bar"><span style="width:${barPct}%"></span></div>
        </div>
      </div>`;
    }).join('');

    observeVisibleGridCards();
  }

  let cardGridObserver = null;
  let visibleCardsTimer = null;
  const currentVisibleCardIds = new Set();

  function observeVisibleGridCards() {
    if (cardGridObserver) cardGridObserver.disconnect();
    currentVisibleCardIds.clear();
    if (!state.selectedListKey || state.gridItems.length <= 24 || typeof IntersectionObserver === 'undefined') return;
    cardGridObserver = new IntersectionObserver((entries) => {
      for (const entry of entries) {
        const cid = entry.target.dataset.cardId;
        if (!cid) continue;
        if (entry.isIntersecting) currentVisibleCardIds.add(cid);
        else currentVisibleCardIds.delete(cid);
      }
      clearTimeout(visibleCardsTimer);
      visibleCardsTimer = setTimeout(() => {
        if (currentVisibleCardIds.size === 0 || !state.selectedListKey) return;
        const missing = Array.from(currentVisibleCardIds).filter((cid) => {
          const m = state.cardMedia[cid];
          return !m || (m.status !== 'ready' && m.status !== 'placeholder' && m.status !== 'failed');
        });
        if (missing.length > 0) {
          post('setVisibleCards', { listKey: state.selectedListKey, cardIds: missing });
        }
      }, 90);
    }, { root: $('gridPane'), rootMargin: '200px 0px' });

    document.querySelectorAll('#itemsGrid .item-card[data-card-id]').forEach((el) => {
      if (el.dataset.cardId) cardGridObserver.observe(el);
    });
  }

  function renderDetailsPanel() {
    const panel = $('detailsPanel');
    const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
    if (!item) {
      panel.classList.add('hidden');
      return;
    }

    panel.classList.remove('hidden');
    const c = item.card;
    const lk = item.linked;
    const isSet = c && c.kind === 'FullSet';
    const isWeap = isWeaponCard(c) || (!c && !!item.previewIsWeapon);
    const isShieldOrJewelry = !!(c && (c.isJewelry || c.isShield)) || (!!lk && lk.hasGenderedArmor === false && !isWeap);
    const isAmmo = c && c.kind === 'Ammo';
    const isUseAll = !!(state.detail && state.detail.summary && state.detail.summary.isUseAll);
    const chance = formatChanceParts(item.dropChance, isUseAll, item.entryCount);

    $('detailsTitle').textContent = item.name;
    const subParts = [];
    if (c) subParts.push(c.armorType, c.slotSummary, c.winningPlugin);
    else if (lk) {
      subParts.push(lk.editorId);
      if (lk.armorCount > 0) subParts.push(plural(lk.armorCount, 'armor', 'armors'));
      if (lk.weaponCount > 0) subParts.push(plural(lk.weaponCount, 'weapon', 'weapons'));
      if (lk.ammoCount > 0) subParts.push(`${lk.ammoCount} ammo`);
    }
    $('detailsSubtitle').textContent = subParts.filter(Boolean).join(' · ');

    const gender = isWeap ? 'male' : getCardGender(item.previewCardId);
    const hasFemale = !isWeap && !isShieldOrJewelry && (!c || c.hasFemaleModel !== false);
    const canSwitchAngles = isSet || isWeaponCard(c);
    const activeViewKey = isWeap ? (state.activeView === 'back' ? 'back' : 'front') : viewKeyFor(gender, isSet ? state.activeView : 'front');
    $('detailsFrame').innerHTML = renderPicture(item.previewCardId, activeViewKey, item.name, true, isWeap, isShieldOrJewelry);
    const dGender = $('detailsGenderButtons');
    dGender.classList.toggle('hidden', isWeap || isShieldOrJewelry || !item.previewCardId);
    if (item.previewCardId && !isWeap) {
      dGender.querySelectorAll('[data-detail-gender]').forEach((b) => {
        const g = b.dataset.detailGender;
        b.classList.toggle('active', g === gender);
        if (g === 'female') {
          b.disabled = !hasFemale;
          b.dataset.tip = hasFemale ? 'Draw and show the female model and textures.' : (c?.femaleModelNote || 'This item has no female model.');
        }
      });
    }
    $('detailsViewButtons').classList.toggle('hidden', !canSwitchAngles);
    const sideBtn = $('detailsSideBtn');
    if (sideBtn) sideBtn.classList.toggle('hidden', isWeap);
    if (canSwitchAngles) {
      $('detailsViewButtons').querySelectorAll('.view-btn').forEach((b) => {
        b.classList.toggle('active', b.dataset.view === (isWeap && state.activeView === 'side' ? 'front' : state.activeView));
      });
    }

    const openTargetKey = (lk && lk.formKeyString) || (c && c.sourceSublistKey) || '';
    $('openLinkedBtn').classList.toggle('hidden', !openTargetKey);
    const missEl = $('detailsMissingLabel');
    if (c && c.missingSlotsLabel) {
      missEl.textContent = c.missingSlotsLabel;
      missEl.classList.remove('hidden');
    } else {
      missEl.classList.add('hidden');
    }

    const stats = [];
    const add = (k, v, tip) => stats.push(`<div class="stat-item" tabindex="0" data-tip="${escapeHtml(tip)}"><span class="stat-k">${escapeHtml(k)}</span><span class="stat-v">${escapeHtml(v)}</span></div>`);
    if (c && isAmmo) {
      const chText = chance.secondary ? `${chance.primary} (${chance.secondary})` : chance.primary;
      add('Drop chance', chText + (item.entryCount >= 2 ? ` · x${item.entryCount}` : ''), chance.tip);
      add('Damage', fmtNum(c.damage), `Base projectile damage.${WEAPON_VALUE_NOTE}`);
      add('Count', `${item.maxItemCount || 1}`, 'Maximum stack count dropped by one entry in this list.');
      add('Weight', fmtNum(c.weight), `Base weight.${WEAPON_VALUE_NOTE}`);
      add('Value', `${c.value}`, `Base gold value.${WEAPON_VALUE_NOTE}`);
    } else if (c && isWeap) {
      const chText = chance.secondary ? `${chance.primary} (${chance.secondary})` : chance.primary;
      add('Drop chance', chText + (item.entryCount >= 2 ? ` · x${item.entryCount}` : ''), chance.tip);
      add('Damage', fmtNum(c.damage), `Base weapon damage.${WEAPON_VALUE_NOTE}`);
      add('Speed', fmtNum(c.speed), `Attack speed multiplier.${WEAPON_VALUE_NOTE}`);
      add('Reach', fmtNum(c.reach), `Weapon reach multiplier.${WEAPON_VALUE_NOTE}`);
      add('Stagger', fmtNum(c.stagger), `Stagger power.${WEAPON_VALUE_NOTE}`);
      add('Crit damage', `${c.criticalDamage || 0}`, `Extra critical hit damage.${WEAPON_VALUE_NOTE}`);
      add('Type', c.weaponHandedness || c.slotSummary || '—', 'One-handed or two-handed category from the winning record.');
      add('Weight', fmtNum(c.weight), `Base weight.${WEAPON_VALUE_NOTE}`);
      add('Value', `${c.value}`, `Base gold value.${WEAPON_VALUE_NOTE}`);
      const enchText = c.enchantmentName
        ? (c.enchantmentCharge > 0 ? `${c.enchantmentName} (${c.enchantmentCharge} charge)` : c.enchantmentName)
        : (c.enchantedVariants?.length ? plural(c.enchantedVariants.length, 'variant', 'variants') : (c.hasEnchantment ? 'Yes' : 'No'));
      add('Enchantment', enchText, `Enchantment and charge on the winning record.${WEAPON_VALUE_NOTE}`);
    } else if (c) {
      const chText = chance.secondary ? `${chance.primary} (${chance.secondary})` : chance.primary;
      add('Drop chance', chText + (item.entryCount >= 2 ? ` · x${item.entryCount}` : ''), chance.tip);
      add('Armor rating', fmtNum(c.armorRating), 'Base armor rating from the winning plugin records.');
      add('Weight', fmtNum(c.weight), 'Base weight total from the winning plugin records.');
      add('Value', `${c.value}`, 'Base gold value from the winning plugin records.');
      add('Enchanted', isSet ? (c.setEnchantedSummary || 'No') : (c.enchantedVariants?.length ? `${plural(c.enchantedVariants.length, 'variant', 'variants')}` : (c.hasEnchantment ? 'Yes' : 'No')), 'Whether this item or any piece in this set can drop enchanted.');
      if (c.totalDropChancePercent !== null && c.totalDropChancePercent !== undefined && c.totalDropChancePercent !== item.dropChance) {
        add('Total chance', fmtPlainPercent(c.totalDropChancePercent), 'Combined chance after multiplying parent and nested list drop rates.');
      }
    } else if (lk) {
      add('Drop chance', chance.primary + (item.entryCount >= 2 ? ` · x${item.entryCount}` : ''), chance.tip);
      add('Armors inside', plural(lk.armorCount, 'armor', 'armors'), 'Total distinct armor records reachable inside this linked list.');
      add('Full sets inside', plural(lk.fullSetCount || 0, 'full set', 'full sets'), 'Number of complete outfit sets directly inside this linked list.');
    }
    $('detailsStats').innerHTML = stats.join('');

    const enchBox = $('detailsEnchSummary');
    if (c && !isSet && c.enchantedVariants && c.enchantedVariants.length > 0) {
      enchBox.innerHTML = `<h3>Enchanted versions</h3>` + c.enchantedVariants.map((v) =>
        `<div class="piece-card-sub"><strong>${escapeHtml(v.name)}</strong> (${escapeHtml(fmtPlainPercent(v.dropChancePercent))}): ${v.effects.map((e) => escapeHtml(e.description || e.name)).join('; ')}</div>`
      ).join('');
      enchBox.classList.remove('hidden');
    } else {
      enchBox.classList.add('hidden');
    }

    const piecesBox = $('detailsPieces');
    if (c && c.setPieces && c.setPieces.length > 0) {
      piecesBox.innerHTML = `<h3>Pieces</h3>` + c.setPieces.map((p) => {
        const enchItems = (p.enchantedVariants || []).map((v) =>
          `<li>${escapeHtml(v.name)} (${escapeHtml(fmtPlainPercent(v.dropChancePercent))})${v.effects?.length ? ': ' + v.effects.map((e) => escapeHtml(e.description || e.name)).join('; ') : ''}</li>`
        ).join('');
        const enchHtml = enchItems ? `<ul class="piece-ench-list">${enchItems}</ul>` : '';
        return `<div class="piece-card">
          <div class="piece-card-top">
            <span>${escapeHtml(p.slotLabel)} — ${escapeHtml(p.name)}</span>
            <span>AR ${fmtNum(p.armorRating)}</span>
          </div>
          <div class="piece-card-sub">${escapeHtml(p.chanceBreakdownText || fmtPlainPercent(p.dropChanceInSublistPercent))} · Wt ${fmtNum(p.weight)} · Val ${p.value}</div>
          ${enchHtml}
        </div>`;
      }).join('');
      piecesBox.classList.remove('hidden');
    } else {
      piecesBox.classList.add('hidden');
    }
  }

  function requestViewIfNeeded(viewName) {
    const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
    if (!item || !item.card) return;
    const isSet = item.card.kind === 'FullSet';
    const isWeap = isWeaponCard(item.card);
    if (!isSet && !isWeap) return;
    if (isWeap && viewName === 'side') viewName = 'front';
    state.activeView = viewName;
    const vk = isWeap ? viewName : viewKeyFor(getCardGender(item.previewCardId), viewName);
    const m = state.cardMedia[item.previewCardId];
    if (!m || !m.views || !m.views[vk]) {
      post('requestViews', { cardId: item.previewCardId, views: [vk] });
    }
    renderDetailsPanel();
  }

  function cycleView() {
    const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
    if (!item || !item.card) return;
    const isSet = item.card.kind === 'FullSet';
    const isWeap = isWeaponCard(item.card);
    if (!isSet && !isWeap) return;
    const order = isWeap ? ['front', 'back'] : ['front', 'side', 'back'];
    requestViewIfNeeded(order[(order.indexOf(state.activeView) + 1) % order.length]);
  }

  function toggleCurrentFavorite() {
    if (!state.selectedListKey) return;
    const row = state.lists.find((l) => l.formKeyString === state.selectedListKey);
    post('toggleFavorite', { listKey: state.selectedListKey, isFavorite: row ? !row.isFavorite : true });
  }

  function renderSettingsModal() {
    const info = state.appInfo || {};
    $('troubleshootingLogToggle').checked = !!info.troubleshootingLogEnabled;
    $('usageWarningsToggle').checked = info.usageWarningsEnabled !== false;
    $('useBodySlideBuildToggle').checked = !!info.useBodySlideBuild;
    $('troubleshootingLogDesc').textContent = `If the app isn't working properly, turn this on, do the same thing again and report it on Nexus. The log is saved here: ${info.logFilePath || '—'}`;

    const rows = [
      ['App version', info.version || '1.0.0'],
      ['Data folder', `${info.dataDirDisplay || info.dataDir || '—'}${info.dataDirIsPortable ? ' (portable)' : ' (user AppData fallback)'}`],
      ['Renderer', info.renderer || 'C# Software GGX Renderer'],
      ['Active source', info.sourceName || 'None'],
      ['Armor lists loaded', info.armorLists ?? '—'],
      ['Weapon/ammo lists loaded', info.weaponLists ?? '—'],
      ['Single items indexed', info.totalSingleItems ?? '—'],
      ['Session pictures (temporary)', info.sessionImagesMb ? `${info.sessionImagesMb} MB (200 MB limit)` : '0.00 MB'],
      ['List index database', info.listIndexMb ? `${info.listIndexMb} MB` : '—'],
      ['Log file (5 MB limit)', info.logFileKb ? `${info.logFileKb} KB` : '—'],
      ['Favorites and custom text', info.userDataKb ? `${info.userDataKb} KB` : '—'],
      ['Total app storage', info.totalStorageMb ? `${info.totalStorageMb} MB` : '—'],
      ['Free disk space', info.freeDiskGb ? `${info.freeDiskGb} GB` : '—']
    ];
    $('settingsKv').innerHTML = rows.map(([k, v]) => `<div class="kv-k">${escapeHtml(k)}</div><div>${escapeHtml(String(v))}</div>`).join('');
  }

  // ---- Events ----
  $('vtableViewport').addEventListener('scroll', renderVirtualRows);
  window.addEventListener('resize', renderVirtualRows);

  document.addEventListener('click', (e) => {
    const vmBtn = e.target.closest('[data-viewmode]');
    if (vmBtn) {
      switchViewMode(vmBtn.dataset.viewmode);
      return;
    }
    const domBtn = e.target.closest('[data-domain]');
    if (domBtn) {
      state.domain = domBtn.dataset.domain;
      state.category = 'all';
      renderFilterBar();
      applyFilters();
      return;
    }
    const icatBtn = e.target.closest('[data-icat]');
    if (icatBtn) {
      state.itemCategory = icatBtn.dataset.icat;
      renderFilterBar();
      applyItemFilters();
      return;
    }
    const isfBtn = e.target.closest('#itemsSearchFieldsBar .sf-chip[data-isf]');
    if (isfBtn) {
      const k = isfBtn.dataset.isf;
      if (state.itemSearchFields.has(k)) {
        if (state.itemSearchFields.size <= 1) return;
        state.itemSearchFields.delete(k);
      } else {
        state.itemSearchFields.add(k);
      }
      document.querySelectorAll('#itemsSearchFieldsBar .sf-chip[data-isf]').forEach((b) => {
        const on = state.itemSearchFields.has(b.dataset.isf);
        b.classList.toggle('active', on);
      });
      applyItemFilters();
      return;
    }
    const jumpListBtn = e.target.closest('[data-jump-list]');
    if (jumpListBtn) {
      const listKey = jumpListBtn.dataset.jumpList;
      switchViewMode('lists');
      state.domain = 'all';
      state.category = 'all';
      renderFilterBar();
      applyFilters();
      navigateTo(listKey, true);
      scrollToListKey(listKey);
      return;
    }
    const itemGenderBtn = e.target.closest('[data-item-gender]');
    if (itemGenderBtn && !itemGenderBtn.disabled && state.selectedSingleItemKey) {
      state.singleItemGender = itemGenderBtn.dataset.itemGender;
      const vk = viewKeyFor(state.singleItemGender, 'front');
      const m = state.itemMedia[state.selectedSingleItemKey];
      if (!m || !m.views || !m.views[vk]) {
        post('requestItemViews', { itemKey: state.selectedSingleItemKey, views: [vk] });
      }
      renderSingleItemDetail();
      return;
    }
    const itemViewBtn = e.target.closest('[data-item-view]');
    if (itemViewBtn && state.selectedSingleItemKey) {
      state.singleItemView = itemViewBtn.dataset.itemView;
      const m = state.itemMedia[state.selectedSingleItemKey];
      if (!m || !m.views || !m.views[state.singleItemView]) {
        post('requestItemViews', { itemKey: state.selectedSingleItemKey, views: [state.singleItemView] });
      }
      renderSingleItemDetail();
      return;
    }
    const sfBtn = e.target.closest('#searchFieldsBar .sf-chip[data-sf]');
    if (sfBtn) {
      const k = sfBtn.dataset.sf;
      if (state.searchFields.has(k)) {
        if (state.searchFields.size <= 1) {
          showBanner('Keep at least one search field turned on.', 2200);
          return;
        }
        state.searchFields.delete(k);
      } else {
        state.searchFields.add(k);
      }
      renderSearchFieldToggles();
      post('saveSearchFields', { fields: Array.from(state.searchFields) });
      applyFilters();
      return;
    }
    const chip = e.target.closest('.filter-chip[data-cat]');
    if (chip) {
      state.category = chip.dataset.cat;
      renderFilterBar();
      applyFilters();
      return;
    }
    const lvBtn = e.target.closest('.level-btn[data-level]');
    if (lvBtn && state.selectedListKey) {
      const lv = parseInt(lvBtn.dataset.level, 10) || 1;
      navigateTo(state.selectedListKey, false, lv);
      return;
    }
    const closeId = e.target.closest('[data-close-modal]')?.dataset.closeModal;
    if (closeId) {
      $(closeId).classList.add('hidden');
      if (closeId === 'enlargedModal') state.enlargedOpen = false;
      return;
    }
    const enTab = e.target.closest('[data-enlarged-view]');
    if (enTab) {
      state.enlargedView = enTab.dataset.enlargedView;
      const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
      if (item && item.previewCardId) {
        const vk = viewKeyFor(getCardGender(item.previewCardId), state.enlargedView);
        const m = state.cardMedia[item.previewCardId];
        if (!m || !m.views || !m.views[vk]) {
          post('requestViews', { cardId: item.previewCardId, views: [vk] });
        }
      }
      renderEnlargedModal();
      return;
    }
    const enGender = e.target.closest('[data-enlarged-gender]');
    if (enGender && !enGender.disabled) {
      const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
      if (item && item.previewCardId) setCardGender(item.previewCardId, enGender.dataset.enlargedGender, true);
      return;
    }
    const dtGender = e.target.closest('[data-detail-gender]');
    if (dtGender && !dtGender.disabled) {
      const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
      if (item && item.previewCardId) setCardGender(item.previewCardId, dtGender.dataset.detailGender, false);
      return;
    }
    const fsChoice = e.target.closest('[data-fs-kind]');
    if (fsChoice) {
      populateFirstStartSources(fsChoice.dataset.fsKind);
      return;
    }
  });

  $('enlargeBtn').addEventListener('click', openEnlargedModal);
  $('detailsFrame').addEventListener('click', (e) => {
    const retry = e.target.closest('[data-retry-card]');
    if (retry) {
      post('retryCard', { cardId: retry.dataset.retryCard, view: retry.dataset.retryView || 'front' });
      return;
    }
    openEnlargedModal();
  });
  $('enlargedViewsGrid').addEventListener('click', (e) => {
    const retry = e.target.closest('[data-retry-card]');
    if (retry) post('retryCard', { cardId: retry.dataset.retryCard, view: retry.dataset.retryView || 'front' });
  });
  $('fsBackBtn').addEventListener('click', () => {
    $('firstStartStep2').classList.add('hidden');
    $('firstStartStep1').classList.remove('hidden');
  });
  $('fsBrowseBtn').addEventListener('click', () => post('browseSource'));
  $('fsStartBtn').addEventListener('click', () => {
    const sourceId = $('fsSourceSelect').value;
    state.firstStartCompleted = true;
    $('firstStartModal').classList.add('hidden');
    post('completeFirstStart', { sourceId });
  });

  $('levelRangeSelect').addEventListener('change', (e) => {
    if (!state.selectedListKey) return;
    const lv = parseInt(e.target.value, 10) || 1;
    navigateTo(state.selectedListKey, false, lv);
  });

  $('cancelLoadBtn').addEventListener('click', () => {
    $('cancelLoadBtn').disabled = true;
    $('loadingStepText').textContent = 'Cancelling…';
    post('cancelSourceLoad');
  });

  $('usageTurnOnLogBtn').addEventListener('click', () => {
    post('setTroubleshootingLog', { enabled: true });
    $('usageWarningBar').classList.add('hidden');
    showBanner('Troubleshooting log turned on. It will save locally until you turn it off in Settings.', 4500);
  });
  $('usageCloseBtn').addEventListener('click', () => $('usageWarningBar').classList.add('hidden'));

  $('troubleshootingLogToggle').addEventListener('change', (e) => {
    post('setTroubleshootingLog', { enabled: !!e.target.checked });
  });
  $('usageWarningsToggle').addEventListener('change', (e) => {
    post('setUsageWarnings', { enabled: !!e.target.checked });
  });
  $('useBodySlideBuildToggle').addEventListener('change', (e) => {
    post('setUseBodySlideBuild', { enabled: !!e.target.checked });
  });
  $('openLogFolderBtn').addEventListener('click', () => post('openLogFolder'));
  $('openDataFolderBtn').addEventListener('click', () => post('openDataFolder'));

  document.querySelectorAll('.sort-btn').forEach((btn) => {
    btn.addEventListener('click', () => {
      const k = btn.dataset.sort;
      if (state.sortKey === k) state.sortDir = state.sortDir === 'asc' ? 'desc' : 'asc';
      else { state.sortKey = k; state.sortDir = 'asc'; }
      applyFilters();
    });
  });

  $('unifiedSearchInput').addEventListener('input', (e) => {
    state.search = e.target.value;
    applyFilters();
  });

  $('vtableRows').addEventListener('click', (e) => {
    const star = e.target.closest('[data-fav-key]');
    if (star) {
      e.stopPropagation();
      const fk = star.dataset.favKey;
      const row = state.lists.find((l) => l.formKeyString === fk);
      if (row) post('toggleFavorite', { listKey: fk, isFavorite: !row.isFavorite });
      return;
    }
    const row = e.target.closest('.vrow[data-key]');
    if (row) navigateTo(row.dataset.key, true);
  });

  $('itemsGrid').addEventListener('click', (e) => {
    const gBtn = e.target.closest('[data-card-gender]');
    if (gBtn) {
      e.stopPropagation();
      if (!gBtn.disabled) setCardGender(gBtn.dataset.cardId, gBtn.dataset.cardGender, false);
      return;
    }
    const retry = e.target.closest('[data-retry-card]');
    if (retry) {
      e.stopPropagation();
      post('retryCard', { cardId: retry.dataset.retryCard, view: retry.dataset.retryView || 'front' });
      return;
    }
    const card = e.target.closest('.item-card[data-item-idx]');
    if (!card) return;
    state.selectedItemIdx = Number(card.dataset.itemIdx);
    state.activeView = 'front';
    renderGrid();
    renderDetailsPanel();
    if (state.enlargedOpen) renderEnlargedModal();
  });

  $('itemsGrid').addEventListener('keydown', (e) => {
    if (e.key !== 'Enter' && e.key !== ' ') return;
    const card = e.target.closest('.item-card[data-item-idx]');
    if (!card || e.target.closest('[data-retry-card]')) return;
    e.preventDefault();
    state.selectedItemIdx = Number(card.dataset.itemIdx);
    state.activeView = 'front';
    renderGrid();
    renderDetailsPanel();
    if (state.enlargedOpen) renderEnlargedModal();
  });

  $('closeDetailsBtn').addEventListener('click', () => {
    state.selectedItemIdx = null;
    renderGrid();
    renderDetailsPanel();
    if (state.enlargedOpen) renderEnlargedModal();
  });

  $('detailsViewButtons').addEventListener('click', (e) => {
    const btn = e.target.closest('[data-view]');
    if (btn) requestViewIfNeeded(btn.dataset.view);
  });

  // Remove duplicate detailsFrame retry listener (merged above with enlarge click).
  $('openLinkedBtn').addEventListener('click', () => {
    const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
    const target = (item && item.linked && item.linked.formKeyString) || (item && item.card && item.card.sourceSublistKey) || '';
    if (target) navigateTo(target, true);
  });

  $('backBtn').addEventListener('click', () => stepHistory(-1));
  $('favHeaderBtn').addEventListener('click', toggleCurrentFavorite);

  $('settingsClearBtn').addEventListener('click', () => post('clearTempData'));
  $('settingsSaveReportBtn').addEventListener('click', () => post('saveReport'));
  $('settingsExportEditsBtn').addEventListener('click', () => post('exportEdits'));
  $('settingsImportEditsBtn').addEventListener('click', () => post('importEdits'));

  $('bulkJsonOpenBtn').addEventListener('click', () => post('openBulkJson'));
  $('bulkJsonReloadBtn').addEventListener('click', () => post('reloadBulkJson'));
  $('bulkCsvExportBtn').addEventListener('click', () => post('exportBulkCsv'));
  $('bulkCsvImportBtn').addEventListener('click', () => post('previewBulkCsvImport'));

  $('reportThisListBtn').addEventListener('click', () => {
    if ($('reportThisListBtn').disabled) return;
    $('saveReportModal').classList.add('hidden');
    post('exportReportCsv', { scope: 'current' });
  });
  $('reportAllListsBtn').addEventListener('click', () => {
    post('exportReportCsv', { scope: 'all' });
  });
  $('reportCancelBtn').addEventListener('click', () => post('cancelReportExport'));

  $('csvImportCancelBtn').addEventListener('click', () => {
    $('csvImportModal').classList.add('hidden');
    post('cancelBulkCsvImport');
  });
  $('csvImportApplyBtn').addEventListener('click', () => {
    $('csvImportModal').classList.add('hidden');
    post('applyBulkCsvImport');
  });

  $('editTextBtn').addEventListener('click', () => {
    if (!state.detail) return;
    state.editOpen = !state.editOpen;
    $('editPanel').classList.toggle('hidden', !state.editOpen);
    if (state.editOpen) {
      $('editNameInput').value = state.detail.summary.customName || '';
      $('editNameInput').placeholder = state.detail.summary.defaultName || '';
      $('editDescInput').value = state.detail.summary.displayDescription || '';
      $('editNameInput').focus();
    }
  });
  $('resetEditBtn').addEventListener('click', () => {
    if (!state.detail) return;
    post('saveEdit', {
      listKey: state.detail.summary.formKeyString,
      customName: '',
      customDescription: ''
    });
  });
  $('cancelEditBtn').addEventListener('click', () => {
    state.editOpen = false;
    $('editPanel').classList.add('hidden');
  });
  $('saveEditBtn').addEventListener('click', () => {
    if (!state.detail) return;
    post('saveEdit', {
      listKey: state.detail.summary.formKeyString,
      customName: $('editNameInput').value,
      customDescription: $('editDescInput').value
    });
  });

  document.addEventListener('keydown', (e) => {
    const tag = (document.activeElement && document.activeElement.tagName) || '';
    const typing = tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT';

    if (e.key === 'Escape') {
      if (!$('enlargedModal').classList.contains('hidden')) {
        $('enlargedModal').classList.add('hidden');
        state.enlargedOpen = false;
      } else if (!$('settingsModal').classList.contains('hidden')) {
        $('settingsModal').classList.add('hidden');
      } else if (state.selectedItemIdx !== null) {
        state.selectedItemIdx = null;
        renderGrid();
        renderDetailsPanel();
      }
      return;
    }
    if (typing) return;

    if (e.key === 'ArrowDown') { e.preventDefault(); stepRow(1); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); stepRow(-1); }
    else if (e.key === 'Tab') { e.preventDefault(); stepHistory(-1); }
    else if (e.key === 'e' || e.key === 'E') {
      const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
      const target = (item && item.linked && item.linked.formKeyString) || (item && item.card && item.card.sourceSublistKey) || '';
      if (target) { e.preventDefault(); navigateTo(target, true); }
    }
    else if (e.key === 'r' || e.key === 'R') { e.preventDefault(); cycleView(); }
    else if (e.key === 'f' || e.key === 'F') { e.preventDefault(); toggleCurrentFavorite(); }
    else if (e.key === ' ') { e.preventDefault(); $('unifiedSearchInput').focus(); }
  });

  // ---- Single Items view ----
  const ITEM_ROW_H = 62;
  const WEAPON_CAT_SET = new Set(['Sword', 'Axe', 'Mace', 'Dagger', 'Greatsword', 'Battleaxe', 'Warhammer', 'Bow', 'Crossbow', 'Staff', 'Other']);
  let visibleItemsTimer = null;

  function applyItemFilters(resetScroll = true) {
    const q = state.itemSearch.trim().toLowerCase();
    const cat = state.itemCategory;
    const plug = state.itemPlugin;
    const sf = state.itemSearchFields;

    state.filteredItems = state.singleItems.filter((it) => {
      if (plug && it.winningPlugin !== plug) return false;
      if (cat === 'Weapons' && !it.isWeapon) return false;
      else if (cat === 'Enchanted' && !it.hasEnchantment) return false;
      else if (cat === 'Favorites' && !it.isFavorite) return false;
      else if (cat !== 'All' && cat !== 'Weapons' && cat !== 'Enchanted' && cat !== 'Favorites' && it.category !== cat) return false;

      if (q) {
        let hit = false;
        if (sf.has('name') && (it.defaultName || '').toLowerCase().includes(q)) hit = true;
        if (sf.has('editorId') && (it.editorId || '').toLowerCase().includes(q)) hit = true;
        if (sf.has('alias') && (it.customName || '').toLowerCase().includes(q)) hit = true;
        if (sf.has('description') && (it.displayDescription || '').toLowerCase().includes(q)) hit = true;
        if (sf.has('plugin') && (it.winningPlugin || '').toLowerCase().includes(q)) hit = true;
        if (!hit) return false;
      }
      return true;
    });

    const dir = state.itemSortDir === 'asc' ? 1 : -1;
    const key = state.itemSortKey;
    state.filteredItems.sort((a, b) => {
      const va = key === 'plugin' ? a.winningPlugin : (key === 'type' ? a.categoryLabel : a.displayName);
      const vb = key === 'plugin' ? b.winningPlugin : (key === 'type' ? b.categoryLabel : b.displayName);
      const cmp = va.localeCompare(vb, undefined, { sensitivity: 'base' });
      return cmp !== 0 ? cmp * dir : a.editorId.localeCompare(b.editorId);
    });

    $('itemsMatchCount').textContent = plural(state.filteredItems.length, 'item', 'items');
    $('emptyItemsMsg').classList.toggle('hidden', state.filteredItems.length > 0);
    document.querySelectorAll('.items-sort-btn').forEach((btn) => {
      const k = btn.dataset.isrot;
      const active = k === state.itemSortKey;
      btn.classList.toggle('active', active);
      const arrow = btn.querySelector('.sort-arrow');
      if (arrow) arrow.textContent = active ? (state.itemSortDir === 'asc' ? ' ▲' : ' ▼') : '';
    });

    state.itemNameCounts = new Map();
    for (const it of state.filteredItems) {
      const nk = (it.displayName || '').toLowerCase();
      state.itemNameCounts.set(nk, (state.itemNameCounts.get(nk) || 0) + 1);
    }

    if (resetScroll) {
      $('itemsViewport').scrollTop = 0;
    }

    // If the active filter/search hides the currently selected item, select the first match or show empty state.
    if (state.selectedSingleItemKey && !state.filteredItems.some((it) => it.formKeyString === state.selectedSingleItemKey)) {
      if (state.filteredItems.length > 0 && resetScroll) {
        const nextFk = state.filteredItems[0].formKeyString;
        state.selectedSingleItemKey = nextFk;
        state.singleItemView = 'front';
        state.singleItemGender = 'male';
        state.itemEditOpen = false;
        $('itemEditPanel').classList.add('hidden');
        post('selectSingleItem', { formKey: nextFk });
        post('requestItemViews', { itemKey: nextFk, views: ['front'] });
      } else {
        state.selectedSingleItemKey = null;
        state.selectedSingleItemDetail = null;
        state.selectedSingleItemLists = [];
        state.itemEditOpen = false;
        $('itemEditPanel').classList.add('hidden');
        renderSingleItemDetail();
      }
    }

    renderVirtualItemRows();
  }

  function renderVirtualItemRows() {
    const vp = $('itemsViewport');
    const spacer = $('itemsSpacer');
    const box = $('itemsRows');
    const total = state.filteredItems.length;
    spacer.style.height = `${total * ITEM_ROW_H}px`;

    if (total === 0) {
      box.innerHTML = '';
      return;
    }

    const scrollTop = vp.scrollTop;
    const viewH = vp.clientHeight || 600;
    const start = Math.max(0, Math.floor(scrollTop / ITEM_ROW_H) - 6);
    const end = Math.min(total - 1, Math.ceil((scrollTop + viewH) / ITEM_ROW_H) + 6);

    const visibleToRender = [];
    let html = '';
    for (let i = start; i <= end; i++) {
      const it = state.filteredItems[i];
      const on = it.formKeyString === state.selectedSingleItemKey;
      const top = i * ITEM_ROW_H;
      const m = state.itemMedia[it.formKeyString];
      const isWeapOrAmmo = !!(it.isWeapon || it.isAmmo);
      const isNeutral = !isWeapOrAmmo && isNeutralItemCategory(it.category);
      const rowSil = isWeapOrAmmo ? WEAPON_SILHOUETTE_SVG : (isNeutral ? NEUTRAL_ITEM_SILHOUETTE_SVG : BODY_SILHOUETTE_SVG);
      const thumbImg = m && m.views && m.views.front
        ? `<img src="${escapeHtml(m.views.front)}" alt="${escapeHtml(it.displayName)}">`
        : rowSil;
      if (!m || (m.status !== 'ready' && m.status !== 'placeholder' && m.status !== 'failed')) {
        visibleToRender.push(it.formKeyString);
      }
      const listCountText = it.containingListCount > 0 ? ` · ${plural(it.containingListCount, 'list', 'lists')}` : '';
      const isDupName = (state.itemNameCounts && (state.itemNameCounts.get((it.displayName || '').toLowerCase()) || 0) > 1);
      const subText = isDupName && it.editorId
        ? `${it.editorId} · ${it.winningPlugin}${listCountText}`
        : `${it.winningPlugin}${listCountText}`;
      html += `<div class="vrow ${on ? 'active' : ''}" style="top:${top}px;height:${ITEM_ROW_H}px" data-item-row-key="${escapeHtml(it.formKeyString)}">
        <button type="button" class="row-star ${it.isFavorite ? 'on' : ''}" data-ifav-key="${escapeHtml(it.formKeyString)}" aria-label="Favorite ${escapeHtml(it.displayName)}" data-tip="${it.isFavorite ? 'Remove item from Favorites.' : 'Add item to Favorites.'}">${it.isFavorite ? '★' : '☆'}</button>
        <button type="button" class="row-select-btn" role="option" aria-selected="${on ? 'true' : 'false'}" data-select-item-key="${escapeHtml(it.formKeyString)}" data-tip="Inspect ${escapeHtml(it.displayName)} (${escapeHtml(it.winningPlugin)}).">
          <div class="item-thumb ${isWeapOrAmmo ? 'is-weapon' : ''}">${thumbImg}</div>
          <div class="row-main">
            <div class="row-top">
              <span class="row-name">${escapeHtml(it.displayName)}</span>
              <span class="item-type-tag">${escapeHtml(it.categoryLabel)}</span>
            </div>
            <div class="row-sub">${escapeHtml(subText)}</div>
          </div>
        </button>
      </div>`;
    }
    box.innerHTML = html;

    if (state.viewMode === 'items' && visibleToRender.length > 0) {
      clearTimeout(visibleItemsTimer);
      visibleItemsTimer = setTimeout(() => {
        post('setVisibleItems', { itemKeys: visibleToRender.slice(0, 24) });
      }, 100);
    }
  }

  function renderSingleItemDetail() {
    const it = state.selectedSingleItemDetail;
    if (!it) {
      $('itemsWelcomeState').classList.remove('hidden');
      $('singleItemDetailView').classList.add('hidden');
      return;
    }

    $('itemsWelcomeState').classList.add('hidden');
    $('singleItemDetailView').classList.remove('hidden');
    $('itemDetailTitle').textContent = it.displayName;
    const orig = $('itemDetailOriginalName');
    if (it.customName && it.defaultName && it.customName !== it.defaultName) {
      orig.textContent = `Original: ${it.defaultName}`;
      orig.classList.remove('hidden');
    } else {
      orig.classList.add('hidden');
    }
    $('itemFavBtn').textContent = it.isFavorite ? '★' : '☆';
    $('itemFavBtn').classList.toggle('on', !!it.isFavorite);
    $('itemDetailTypeTag').textContent = it.categoryLabel;
    $('itemDetailMeta').textContent = `${it.winningPlugin} · ${it.editorId || it.formKeyString} · ${it.formKeyString}`;
    const desc = $('itemDetailDesc');
    if (it.displayDescription) {
      desc.textContent = it.displayDescription;
      desc.classList.remove('hidden');
    } else {
      desc.classList.add('hidden');
    }

    const isWeapOrAmmo = !!(it.isWeapon || it.isAmmo);
    const isJewelry = !!it.isJewelry;
    const isNeutral = !isWeapOrAmmo && (isJewelry || isNeutralItemCategory(it.category));
    const sil = isWeapOrAmmo ? WEAPON_SILHOUETTE_SVG : (isNeutral ? NEUTRAL_ITEM_SILHOUETTE_SVG : BODY_SILHOUETTE_SVG);
    const viewKey = isWeapOrAmmo
      ? (state.singleItemView === 'back' ? 'back' : 'front')
      : (isJewelry ? 'front' : viewKeyFor(state.singleItemGender, 'front'));

    const m = state.itemMedia[it.formKeyString];
    const drawingSet = state.itemViewDrawing[it.formKeyString];
    const failMap = state.itemFailedViews[it.formKeyString];
    const failReason = failMap && failMap[viewKey];

    let frameHtml;
    if (m && m.views && m.views[viewKey]) {
      frameHtml = `<img src="${escapeHtml(m.views[viewKey])}" alt="${escapeHtml(it.displayName)}">`;
    } else if (m && (m.status === 'placeholder' || m.reason === 'No visible weapon model' || failReason === 'No visible weapon model')) {
      frameHtml = `<div class="pic-state placeholder"><span class="pic-label">No visible weapon model</span></div>`;
    } else if (failReason || (m && m.status === 'failed' && !failMap)) {
      const r = failReason || m.reason || 'Geometry or texture error.';
      frameHtml = `<div class="pic-state failed"><span class="pic-label">Couldn't draw this item</span><span class="pic-reason">${escapeHtml(r)}</span><button type="button" class="ctrl-btn" data-iretry-key="${escapeHtml(it.formKeyString)}" data-iretry-view="${escapeHtml(viewKey)}" data-tip="Try drawing this item again.">Try again</button></div>`;
    } else if (drawingSet && drawingSet.has(viewKey)) {
      frameHtml = `<div class="pic-state drawing">${sil}<span class="pic-label">Drawing…</span></div>`;
    } else {
      frameHtml = `<div class="pic-state">${sil}<span class="pic-label">Waiting</span></div>`;
    }
    $('singleItemFrame').innerHTML = frameHtml;

    const gBar = $('itemGenderButtons');
    gBar.classList.toggle('hidden', isWeapOrAmmo || isJewelry);
    if (!isWeapOrAmmo && !isJewelry) {
      gBar.querySelectorAll('[data-item-gender]').forEach((b) => {
        b.classList.toggle('active', b.dataset.itemGender === state.singleItemGender);
        if (b.dataset.itemGender === 'female') {
          b.disabled = !it.hasFemaleModel;
        }
      });
    }

    const vBar = $('itemViewButtons');
    vBar.classList.toggle('hidden', !isWeapOrAmmo);
    if (isWeapOrAmmo) {
      vBar.querySelectorAll('[data-item-view]').forEach((b) => {
        b.classList.toggle('active', b.dataset.itemView === (state.singleItemView === 'back' ? 'back' : 'front'));
      });
    }

    const stats = [];
    const add = (k, v, tip) => stats.push(`<div class="stat-item" tabindex="0" data-tip="${escapeHtml(tip)}"><span class="stat-k">${escapeHtml(k)}</span><span class="stat-v">${escapeHtml(v)}</span></div>`);
    if (it.isAmmo) {
      add('Damage', fmtNum(it.damage), `Base projectile damage.${WEAPON_VALUE_NOTE}`);
      add('Kind', it.handedness || 'Ammo', 'Arrow or bolt projectile type.');
      add('Weight', fmtNum(it.weight), `Base weight.${WEAPON_VALUE_NOTE}`);
      add('Value', `${it.value}`, `Base gold value.${WEAPON_VALUE_NOTE}`);
    } else if (it.isWeapon) {
      add('Damage', fmtNum(it.damage), `Base weapon damage.${WEAPON_VALUE_NOTE}`);
      add('Speed', fmtNum(it.speed), `Attack speed multiplier.${WEAPON_VALUE_NOTE}`);
      add('Reach', fmtNum(it.reach), `Weapon reach multiplier.${WEAPON_VALUE_NOTE}`);
      add('Stagger', fmtNum(it.stagger), `Stagger power.${WEAPON_VALUE_NOTE}`);
      add('Crit damage', `${it.criticalDamage || 0}`, `Extra critical hit damage.${WEAPON_VALUE_NOTE}`);
      add('Type', it.handedness || '—', 'One-handed or two-handed category.');
      add('Weight', fmtNum(it.weight), `Base weight.${WEAPON_VALUE_NOTE}`);
      add('Value', `${it.value}`, `Base gold value.${WEAPON_VALUE_NOTE}`);
      const enchStr = it.enchantmentName
        ? (it.enchantmentCharge > 0 ? `${it.enchantmentName} (${it.enchantmentCharge} charge)` : it.enchantmentName)
        : (it.hasEnchantment ? 'Yes' : 'No');
      add('Enchantment', enchStr, `Enchantment and charge on the winning record.${WEAPON_VALUE_NOTE}`);
    } else {
      add('Armor rating', fmtNum(it.armorRating), 'Base armor rating from the winning plugin record.');
      add('Slot', it.slotSummary || '—', 'Equipment slot(s) occupied by this item.');
      add('Weight', fmtNum(it.weight), 'Base weight from the winning plugin record.');
      add('Value', `${it.value}`, 'Base gold value from the winning plugin record.');
      add('Enchantment', it.enchantmentName || (it.hasEnchantment ? 'Yes' : 'No'), 'Enchantment on the winning record.');
    }
    $('singleItemStats').innerHTML = stats.join('');

    const enchEl = $('singleItemEnch');
    if (it.enchantmentEffects && it.enchantmentEffects.length > 0) {
      enchEl.innerHTML = `<h3>${escapeHtml(it.enchantmentName || 'Enchantment')}</h3>` +
        it.enchantmentEffects.map((e) => `<div class="piece-card-sub">${escapeHtml(e.description || e.name)}</div>`).join('');
      enchEl.classList.remove('hidden');
    } else {
      enchEl.classList.add('hidden');
    }

    const lists = state.selectedSingleItemLists || [];
    $('containingListsCount').textContent = String(lists.length);
    $('containingListsWrap').innerHTML = lists.length === 0
      ? '<div class="empty-msg">Not found in any leveled list.</div>'
      : lists.map((l) =>
        `<button type="button" class="containing-list-link" data-jump-list="${escapeHtml(l.formKeyString)}" data-tip="Open ${escapeHtml(l.defaultName)} in Leveled lists view.">
          <span>${escapeHtml(l.defaultName)}</span>
          <span class="containing-list-plugin">${escapeHtml(l.winningPlugin)}</span>
        </button>`
      ).join('');
  }

  $('itemsViewport').addEventListener('scroll', renderVirtualItemRows);
  $('itemsSearchInput').addEventListener('input', (e) => {
    state.itemSearch = e.target.value;
    applyItemFilters();
  });
  $('itemsPluginFilter').addEventListener('change', (e) => {
    state.itemPlugin = e.target.value;
    applyItemFilters();
  });
  $('itemsExportCsvBtn').addEventListener('click', () => {
    post('exportItemsCsv', { itemKeys: state.filteredItems.map((i) => i.formKeyString) });
  });
  document.querySelectorAll('.items-sort-btn').forEach((btn) => {
    btn.addEventListener('click', () => {
      const k = btn.dataset.isrot;
      if (state.itemSortKey === k) state.itemSortDir = state.itemSortDir === 'asc' ? 'desc' : 'asc';
      else { state.itemSortKey = k; state.itemSortDir = 'asc'; }
      applyItemFilters();
    });
  });
  $('itemsRows').addEventListener('click', (e) => {
    const star = e.target.closest('[data-ifav-key]');
    if (star) {
      e.stopPropagation();
      const fk = star.dataset.ifavKey;
      const row = state.singleItems.find((i) => i.formKeyString === fk);
      if (row) post('toggleFavorite', { listKey: fk, isFavorite: !row.isFavorite });
      return;
    }
    const row = e.target.closest('[data-item-row-key]');
    if (!row) return;
    const fk = row.dataset.itemRowKey;
    state.selectedSingleItemKey = fk;
    state.singleItemView = 'front';
    state.singleItemGender = 'male';
    state.itemEditOpen = false;
    $('itemEditPanel').classList.add('hidden');
    renderVirtualItemRows();
    post('selectSingleItem', { formKey: fk });
    post('requestItemViews', { itemKey: fk, views: ['front'] });
  });
  $('itemFavBtn').addEventListener('click', () => {
    if (!state.selectedSingleItemKey) return;
    const row = state.singleItems.find((i) => i.formKeyString === state.selectedSingleItemKey);
    post('toggleFavorite', { listKey: state.selectedSingleItemKey, isFavorite: row ? !row.isFavorite : true });
  });
  $('itemEditTextBtn').addEventListener('click', () => {
    if (!state.selectedSingleItemDetail) return;
    state.itemEditOpen = !state.itemEditOpen;
    $('itemEditPanel').classList.toggle('hidden', !state.itemEditOpen);
    if (state.itemEditOpen) {
      $('itemEditNameInput').value = state.selectedSingleItemDetail.customName || '';
      $('itemEditNameInput').placeholder = state.selectedSingleItemDetail.defaultName || '';
      $('itemEditDescInput').value = state.selectedSingleItemDetail.displayDescription || '';
      $('itemEditNameInput').focus();
    }
  });
  $('itemSaveEditBtn').addEventListener('click', () => {
    if (!state.selectedSingleItemDetail) return;
    post('saveEdit', {
      listKey: state.selectedSingleItemDetail.formKeyString,
      customName: $('itemEditNameInput').value,
      customDescription: $('itemEditDescInput').value
    });
  });
  $('itemResetEditBtn').addEventListener('click', () => {
    if (!state.selectedSingleItemDetail) return;
    post('saveEdit', { listKey: state.selectedSingleItemDetail.formKeyString, customName: '', customDescription: '' });
  });
  $('itemCancelEditBtn').addEventListener('click', () => {
    state.itemEditOpen = false;
    $('itemEditPanel').classList.add('hidden');
  });
  $('singleItemFrame').addEventListener('click', (e) => {
    const retry = e.target.closest('[data-iretry-key]');
    if (retry) {
      post('requestItemViews', { itemKey: retry.dataset.iretryKey, views: [retry.dataset.iretryView || 'front'], forceRetry: true });
    }
  });

  // Minimal automated screenshot/debug hooks
  window.__llvDebug = {
    setDomain: (dom) => { state.domain = dom; state.category = 'all'; renderFilterBar(); applyFilters(); },
    selectFirstItem: () => {
      if (state.gridItems.length > 0) {
        state.selectedItemIdx = 0;
        state.activeView = 'front';
        renderGrid();
        renderDetailsPanel();
      }
    },
    openItemsView: (cat) => {
      state.itemCategory = cat || 'All';
      switchViewMode('items');
    },
    selectFirstSingleItem: () => {
      if (state.filteredItems.length > 0) {
        const fk = state.filteredItems[0].formKeyString;
        state.selectedSingleItemKey = fk;
        state.singleItemView = 'front';
        renderVirtualItemRows();
        post('selectSingleItem', { formKey: fk });
        post('requestItemViews', { itemKey: fk, views: ['front'] });
      }
    },
    openList: (key) => { navigateTo(key, true); scrollToListKey(key); },
    openListAtLevel: (key, lv) => { navigateTo(key, true, lv); scrollToListKey(key); },
    setScrollTop: (y) => { $('vtableViewport').scrollTop = y; renderVirtualRows(); },
    selectItemByName: (needle) => {
      const idx = state.gridItems.findIndex((it) => it.name.toLowerCase().includes(needle.toLowerCase()));
      state.selectedItemIdx = idx >= 0 ? idx : (state.gridItems.length > 0 ? 0 : null);
      state.activeView = 'front';
      renderGrid();
      renderDetailsPanel();
    },
    closeDetails: () => { state.selectedItemIdx = null; renderGrid(); renderDetailsPanel(); },
    showTooltipOn: (selector) => {
      const el = document.querySelector(selector);
      if (el) showTooltipFor(el);
    },
    hideTooltip,
    showUsageWarning: (kind, msg) => showUsageWarning(msg),
    openEnlarged: () => openEnlargedModal(),
    closeModals: () => {
      state.enlargedOpen = false;
      $('enlargedModal').classList.add('hidden');
      $('settingsModal').classList.add('hidden');
      $('firstStartModal').classList.add('hidden');
    },
    openFirstStart: () => openFirstStartModal(),
    openFirstStartStep2: (kind) => populateFirstStartSources(kind || 'mo2'),
    openSaveReport: (hasActive) => {
      $('reportThisListBtn').disabled = !hasActive;
      $('saveReportModal').classList.remove('hidden');
    },
    getBigListStats: () => {
      const pane = $('gridPane');
      const pRect = pane.getBoundingClientRect();
      const cards = Array.from(document.querySelectorAll('#itemsGrid .item-card[data-card-id]'));
      let onScreen = 0;
      let rendered = 0;
      for (const el of cards) {
        const r = el.getBoundingClientRect();
        if (r.width > 0 && r.height > 0 && r.bottom > pRect.top && r.top < pRect.bottom) onScreen++;
        const cid = el.dataset.cardId;
        const m = cid && state.cardMedia[cid];
        if (m && (m.status === 'ready' || m.status === 'placeholder' || m.status === 'failed')) rendered++;
      }
      return {
        totalCardsInList: state.gridItems.length,
        cardsOnScreen: onScreen,
        renderedCards: rendered,
        scrollHeight: pane.scrollHeight,
        clientHeight: pane.clientHeight,
        scrollTop: pane.scrollTop
      };
    },
    scrollGridTo: (y) => {
      const pane = $('gridPane');
      pane.scrollTop = y;
      return pane.scrollTop;
    },
    clickDetailBackView: () => {
      const btn = document.querySelector('#detailsViewButtons [data-view="back"]');
      if (btn) btn.click();
      return !!btn;
    },
    getWeaponViewState: () => {
      const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
      const cid = item && item.previewCardId;
      const m = cid && state.cardMedia[cid];
      const img = document.querySelector('#detailsFrame img');
      return {
        cardId: cid || '',
        activeView: state.activeView,
        frontUrl: m && m.views ? (m.views.front || '') : '',
        backUrl: m && m.views ? (m.views.back || '') : '',
        imgSrc: img ? img.src : '',
        imgComplete: img ? img.complete : false,
        imgWidth: img ? img.naturalWidth : 0
      };
    },
    selectSingleItemWithLists: () => {
      const hit = state.filteredItems.find((i) => i.containingListCount > 0);
      if (!hit) return '';
      state.selectedSingleItemKey = hit.formKeyString;
      state.singleItemView = 'front';
      state.singleItemGender = 'male';
      renderVirtualItemRows();
      post('selectSingleItem', { formKey: hit.formKeyString });
      post('requestItemViews', { itemKey: hit.formKeyString, views: ['front'] });
      return hit.formKeyString;
    },
    scrollItemsTo: (y) => {
      const vp = $('itemsViewport');
      vp.scrollTop = y;
      renderVirtualItemRows();
      return { scrollTop: vp.scrollTop, scrollHeight: vp.scrollHeight };
    },
    getSingleItemDomState: () => {
      const btn = document.querySelector('#containingListsWrap [data-jump-list]');
      return {
        viewMode: state.viewMode,
        selectedListKey: state.selectedListKey || '',
        selectedSingleItemKey: state.selectedSingleItemKey || '',
        detailTitle: $('itemDetailTitle').textContent || '',
        detailDesc: $('itemDetailDesc').textContent || '',
        firstContainingListKey: btn ? (btn.dataset.jumpList || '') : ''
      };
    },
    clickFirstContainingList: () => {
      const btn = document.querySelector('#containingListsWrap [data-jump-list]');
      if (!btn) return '';
      const key = btn.dataset.jumpList || '';
      btn.click();
      return key;
    },
    editCurrentSingleItem: (alias, desc) => {
      $('itemEditTextBtn').click();
      $('itemEditNameInput').value = alias;
      $('itemEditDescInput').value = desc;
      $('itemSaveEditBtn').click();
      return true;
    },
    showCsvImportPreview: (preview) => showCsvImportPreviewModal(preview),
    setSearch: (text, fields) => {
      state.search = text || '';
      $('unifiedSearchInput').value = state.search;
      if (Array.isArray(fields) && fields.length > 0) {
        state.searchFields = new Set(fields);
        renderSearchFieldToggles();
      }
      applyFilters();
      return state.filtered.length;
    },
    applyMockAliasAndDesc: (key, alias, desc) => {
      const r = state.lists.find((l) => l.formKeyString === key);
      if (r) {
        r.customName = alias;
        r.customDescription = desc;
        r.displayName = alias || r.defaultName;
        r.displayDescription = desc || r.defaultDescription;
      }
      if (state.detail && state.detail.summary.formKeyString === key) {
        state.detail.summary.customName = alias;
        state.detail.summary.customDescription = desc;
        state.detail.summary.displayName = alias || state.detail.summary.defaultName;
        state.detail.summary.displayDescription = desc || state.detail.summary.defaultDescription;
        renderDetail();
      }
      applyFilters();
    },
    selectEnlargedView: (v) => { state.enlargedView = v; renderEnlargedModal(); },
    setCategory: (cat) => { state.category = cat; renderFilterBar(); applyFilters(); },
    setSelectedGender: (gender) => {
      const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
      if (item && item.previewCardId) setCardGender(item.previewCardId, gender, true);
    },
    getSelectedItemPreviewId: () => {
      const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
      return item ? item.previewCardId : '';
    },
    clickOpenLinked: () => { $('openLinkedBtn').click(); },
    clickBack: () => { $('backBtn').click(); },
    getBackDisabled: () => $('backBtn').disabled,
    getActiveListKey: () => state.selectedListKey || '',
    getActiveDetailCount: () => $('detailCount').textContent || '',
    getMultiPickNote: () => $('multiPickNote').classList.contains('hidden') ? '' : ($('multiPickNote').textContent || ''),
    getEmptyListsMessage: () => $('emptyListsMsg').classList.contains('hidden') ? '' : ($('emptyListsMsg').textContent || ''),
    areEnlargedImagesReady: (gender) => {
      const item = state.selectedItemIdx !== null ? state.gridItems[state.selectedItemIdx] : null;
      if (!item || !item.previewCardId) return false;
      const m = state.cardMedia[item.previewCardId];
      if (!m || !m.views) return false;
      return ['front', 'side', 'back'].every((a) => Boolean(m.views[viewKeyFor(gender, a)]));
    },
    setMockCardStates: () => {
      const ids = state.gridItems.map((it) => it.previewCardId).filter(Boolean);
      if (ids[0]) {
        state.cardMedia[ids[0]] = { status: 'waiting', views: {} };
        if (state.cardViewDrawing[ids[0]]) state.cardViewDrawing[ids[0]].clear();
      }
      if (ids[1]) {
        state.cardMedia[ids[1]] = { status: 'drawing', views: {} };
      }
      if (ids[3]) {
        state.cardMedia[ids[3]] = { status: 'failed', views: {}, reason: 'Missing mesh file in active mods.' };
      }
      renderGrid();
      renderDetailsPanel();
    }
  };

  function showCsvImportPreviewModal(preview) {
    const rows = [
      ['Total rows read', preview.totalRows ?? 0],
      ['Rows that will change', preview.changedRows ?? 0],
      ['Unchanged rows', preview.unchangedRows ?? 0],
      ['Unknown lists', preview.unknownRows ?? 0],
      ['Broken rows', preview.brokenRows ?? 0]
    ];
    $('csvImportSummary').innerHTML = rows.map(([k, v]) => `<div class="kv-k">${escapeHtml(k)}</div><div>${escapeHtml(String(v))}</div>`).join('');
    const issuesEl = $('csvImportIssues');
    const issues = preview.sampleIssues || [];
    if (issues.length > 0) {
      issuesEl.innerHTML = issues.map((s) => `<li>${escapeHtml(s)}</li>`).join('');
      issuesEl.classList.remove('hidden');
    } else {
      issuesEl.classList.add('hidden');
    }
    $('csvImportApplyBtn').disabled = (preview.changedRows || 0) === 0;
    $('csvImportModal').classList.remove('hidden');
  }

  function handleHostMessage(msg) {
    switch (msg.type) {
      case 'init':
        state.sources = msg.sources || [];
        state.appInfo = msg.appInfo || {};
        if (Array.isArray(msg.searchFields) && msg.searchFields.length > 0) {
          state.searchFields = new Set(msg.searchFields);
        }
        renderSearchFieldToggles();
        state.firstStartCompleted = msg.firstStartCompleted !== false;
        if (!state.firstStartCompleted) openFirstStartModal();
        break;

      case 'openSaveReportModal': {
        const hasActive = !!msg.hasActiveList;
        const btn = $('reportThisListBtn');
        btn.disabled = !hasActive;
        btn.dataset.tip = hasActive
          ? 'Export every item in the currently open list as a readable Excel CSV.'
          : 'Open a leveled list first to export only that list.';
        $('reportProgressWrap').classList.add('hidden');
        $('saveReportModal').classList.remove('hidden');
        break;
      }

      case 'reportProgress': {
        const wrap = $('reportProgressWrap');
        if (msg.active) {
          wrap.classList.remove('hidden');
          $('reportProgressLabel').textContent = `Exporting ${msg.done} of ${msg.total} lists…`;
        } else {
          wrap.classList.add('hidden');
          $('saveReportModal').classList.add('hidden');
        }
        break;
      }

      case 'csvImportPreview':
        showCsvImportPreviewModal(msg.preview || {});
        break;

      case 'editsReloaded': {
        const edits = msg.edits || {};
        const lowerEdits = new Map();
        for (const k of Object.keys(edits)) lowerEdits.set(k.toLowerCase(), edits[k]);
        for (const l of state.lists) {
          const e = lowerEdits.get(l.formKeyString.toLowerCase());
          l.customName = e ? (e.customName || '') : '';
          l.customDescription = e ? (e.customDescription || '') : '';
          l.displayName = l.customName || l.defaultName;
          l.displayDescription = l.customDescription || l.defaultDescription;
        }
        for (const it of state.singleItems) {
          const e = lowerEdits.get(it.formKeyString.toLowerCase());
          it.customName = e ? (e.customName || '') : '';
          it.customDescription = e ? (e.customDescription || '') : '';
          it.displayName = it.customName || it.defaultName;
          it.displayDescription = it.customDescription || '';
        }
        if (state.detail) {
          const e = lowerEdits.get(state.detail.summary.formKeyString.toLowerCase());
          state.detail.summary.customName = e ? (e.customName || '') : '';
          state.detail.summary.customDescription = e ? (e.customDescription || '') : '';
          state.detail.summary.displayName = state.detail.summary.customName || state.detail.summary.defaultName;
          state.detail.summary.displayDescription = state.detail.summary.customDescription || state.detail.summary.defaultDescription;
          renderDetail();
        }
        if (state.selectedSingleItemDetail) {
          const e = lowerEdits.get(state.selectedSingleItemDetail.formKeyString.toLowerCase());
          state.selectedSingleItemDetail.customName = e ? (e.customName || '') : '';
          state.selectedSingleItemDetail.customDescription = e ? (e.customDescription || '') : '';
          state.selectedSingleItemDetail.displayName = state.selectedSingleItemDetail.customName || state.selectedSingleItemDetail.defaultName;
          state.selectedSingleItemDetail.displayDescription = state.selectedSingleItemDetail.customDescription || '';
          renderSingleItemDetail();
        }
        if (state.viewMode === 'items') applyItemFilters(false);
        else applyFilters(false);
        break;
      }

      case 'openSettings':
        state.appInfo = msg.appInfo || state.appInfo;
        renderSettingsModal();
        $('settingsModal').classList.remove('hidden');
        break;

      case 'usageWarning':
        showUsageWarning(msg.message || 'High resource usage detected.');
        break;

      case 'status':
        showBanner(msg.text || '', msg.autoHideMs || 0);
        break;

      case 'sourceLoadStart':
        showBanner('');
        resetAllSourceViewState();
        applyFilters(true);
        renderDetail();
        applyItemFilters(true);
        renderSingleItemDetail();
        $('loadingProfileName').textContent = msg.label || 'Loading profile…';
        $('loadingStepText').textContent = msg.step || 'Starting…';
        $('loadingBarFill').style.width = `${Math.max(0, Math.min(100, msg.percent || 5))}%`;
        $('loadingBarTrack').setAttribute('aria-valuenow', String(Math.max(0, Math.min(100, msg.percent || 5))));
        $('loadingPercentText').textContent = `${Math.max(0, Math.min(100, msg.percent || 5))}%`;
        $('cancelLoadBtn').disabled = !msg.canCancel;
        $('loadingOverlay').classList.remove('hidden');
        break;

      case 'sourceLoadProgress': {
        const pct = Math.max(0, Math.min(100, Math.round(msg.percent || 0)));
        if (msg.step) $('loadingStepText').textContent = msg.step;
        $('loadingBarFill').style.width = `${pct}%`;
        $('loadingBarTrack').setAttribute('aria-valuenow', String(pct));
        $('loadingPercentText').textContent = `${pct}%`;
        break;
      }

      case 'sourceLoadCancelled':
        $('loadingOverlay').classList.add('hidden');
        $('cancelLoadBtn').disabled = false;
        break;

      case 'catalogLoaded':
        $('loadingOverlay').classList.add('hidden');
        $('cancelLoadBtn').disabled = false;
        state.appInfo = msg.appInfo || state.appInfo;
        resetAllSourceViewState();
        state.lists = (msg.lists || []).map((l) => ({
          ...l,
          armorBlob: (l.searchableArmorNames || []).join(' | ').toLowerCase()
        }));
        if (!msg.preservedSelection) {
          state.history = [];
          state.historyPos = -1;
        }
        applyFilters(false);
        applyItemFilters(true);
        renderSingleItemDetail();
        if (state.filtered.length > 0 && msg.initialListKey) {
          navigateTo(msg.initialListKey, !msg.preservedSelection);
          scrollToListKey(msg.initialListKey);
        } else {
          renderDetail();
        }
        if (state.viewMode === 'items') {
          post('getItems');
        }
        break;

      case 'listDetail':
        state.detail = msg.detail;
        state.selectedLevel = msg.detail.playerLevel;
        state.gridItems = buildGridItems(msg.detail);
        state.selectedItemIdx = null;
        $('gridPane').scrollTop = 0;
        if (msg.media) {
          for (const [cid, m] of Object.entries(msg.media)) {
            if (!state.cardMedia[cid] || state.cardMedia[cid].status !== 'ready') {
              state.cardMedia[cid] = m;
            }
          }
        }
        renderDetail();
        break;

      case 'cardState':
        state.cardMedia[msg.cardId] = {
          ...(state.cardMedia[msg.cardId] || { views: {} }),
          status: msg.status
        };
        renderGrid();
        renderDetailsPanel();
        break;

      case 'cardViewState':
        if (!state.cardViewDrawing[msg.cardId]) state.cardViewDrawing[msg.cardId] = new Set();
        for (const v of (msg.views || [])) {
          if (msg.status === 'drawing') state.cardViewDrawing[msg.cardId].add(v);
          else state.cardViewDrawing[msg.cardId].delete(v);
        }
        renderDetailsPanel();
        break;

      case 'cardRendered': {
        if (!state.cardMedia[msg.cardId]) state.cardMedia[msg.cardId] = { status: 'waiting', views: {} };
        const prev = state.cardMedia[msg.cardId];
        const mergedViews = { ...(prev.views || {}), ...(msg.views || {}) };
        if (msg.views && state.cardViewDrawing[msg.cardId]) {
          for (const vName of Object.keys(msg.views)) {
            state.cardViewDrawing[msg.cardId].delete(vName);
            if (state.cardFailedViews[msg.cardId]) delete state.cardFailedViews[msg.cardId][vName];
          }
        }
        if (msg.status === 'failed' && Array.isArray(msg.failedViews)) {
          if (!state.cardFailedViews[msg.cardId]) state.cardFailedViews[msg.cardId] = {};
          for (const fv of msg.failedViews) {
            if (state.cardViewDrawing[msg.cardId]) state.cardViewDrawing[msg.cardId].delete(fv);
            state.cardFailedViews[msg.cardId][fv] = msg.reason || 'Geometry or texture error.';
          }
        }
        if (!msg.fromCache && msg.views) {
          for (const vName of Object.keys(msg.views)) {
            state.freshCardViews.add(`${msg.cardId}|${vName}`);
          }
        }
        state.cardMedia[msg.cardId] = {
          status: msg.status === 'failed' && Object.keys(mergedViews).length > 0 ? 'ready' : msg.status,
          views: mergedViews,
          reason: msg.reason || '',
          fromCache: !!msg.fromCache
        };
        renderGrid();
        renderDetailsPanel();
        if (state.enlargedOpen) renderEnlargedModal();
        break;
      }

      case 'singleItemsLoaded': {
        state.singleItems = (msg.items || []).map((r) => {
          const customName = r.cn || '';
          const customDescription = r.cd || '';
          return {
            formKeyString: r.k,
            editorId: r.e,
            defaultName: r.n,
            customName,
            customDescription,
            displayName: customName || r.n,
            displayDescription: customDescription,
            winningPlugin: r.p,
            category: r.c,
            categoryLabel: r.l,
            isWeapon: !!r.w,
            isAmmo: !!r.a,
            hasEnchantment: !!r.en,
            isFavorite: !!r.f,
            containingListCount: r.lc || 0
          };
        });
        state.itemPlugins = msg.plugins || [];
        state.singleItemsLoaded = true;
        const pSel = $('itemsPluginFilter');
        pSel.innerHTML = '<option value="">All plugins</option>' +
          state.itemPlugins.map((p) => `<option value="${escapeHtml(p)}">${escapeHtml(p)}</option>`).join('');
        applyItemFilters();
        break;
      }

      case 'singleItemDetail':
        state.selectedSingleItemDetail = msg.item;
        state.selectedSingleItemLists = msg.containingLists || [];
        renderSingleItemDetail();
        break;

      case 'itemViewState':
        if (!state.itemViewDrawing[msg.itemKey]) state.itemViewDrawing[msg.itemKey] = new Set();
        for (const v of (msg.views || [])) {
          if (msg.status === 'drawing') state.itemViewDrawing[msg.itemKey].add(v);
          else state.itemViewDrawing[msg.itemKey].delete(v);
        }
        if (state.selectedSingleItemKey === msg.itemKey) renderSingleItemDetail();
        break;

      case 'itemRendered': {
        if (!state.itemMedia[msg.itemKey]) state.itemMedia[msg.itemKey] = { status: 'waiting', views: {} };
        const prev = state.itemMedia[msg.itemKey];
        const merged = { ...(prev.views || {}), ...(msg.views || {}) };
        if (msg.views && state.itemViewDrawing[msg.itemKey]) {
          for (const vn of Object.keys(msg.views)) {
            state.itemViewDrawing[msg.itemKey].delete(vn);
            if (state.itemFailedViews[msg.itemKey]) delete state.itemFailedViews[msg.itemKey][vn];
          }
        }
        if (msg.status === 'failed' && Array.isArray(msg.failedViews)) {
          if (!state.itemFailedViews[msg.itemKey]) state.itemFailedViews[msg.itemKey] = {};
          for (const fv of msg.failedViews) {
            if (state.itemViewDrawing[msg.itemKey]) state.itemViewDrawing[msg.itemKey].delete(fv);
            state.itemFailedViews[msg.itemKey][fv] = msg.reason || 'Geometry or texture error.';
          }
        }
        state.itemMedia[msg.itemKey] = {
          status: msg.status === 'failed' && Object.keys(merged).length > 0 ? 'ready' : msg.status,
          views: merged,
          reason: msg.reason || ''
        };
        if (state.viewMode === 'items') {
          renderVirtualItemRows();
          if (state.selectedSingleItemKey === msg.itemKey) renderSingleItemDetail();
        }
        break;
      }

      case 'favoriteUpdated': {
        const r = state.lists.find((l) => l.formKeyString === msg.listKey);
        if (r) r.isFavorite = !!msg.isFavorite;
        const si = state.singleItems.find((i) => i.formKeyString === msg.listKey);
        if (si) si.isFavorite = !!msg.isFavorite;
        if (state.selectedSingleItemDetail && state.selectedSingleItemDetail.formKeyString === msg.listKey) {
          state.selectedSingleItemDetail.isFavorite = !!msg.isFavorite;
          renderSingleItemDetail();
        }
        if (state.detail && state.detail.summary.formKeyString === msg.listKey) {
          state.detail.summary.isFavorite = !!msg.isFavorite;
        }
        if (state.viewMode === 'items') applyItemFilters(false);
        else if (state.category === 'favorites') applyFilters(false);
        else renderVirtualRows();
        renderDetail();
        break;
      }

      case 'editSaved': {
        state.editOpen = false;
        state.itemEditOpen = false;
        $('editPanel').classList.add('hidden');
        $('itemEditPanel').classList.add('hidden');
        const r = state.lists.find((l) => l.formKeyString === msg.listKey);
        if (r) {
          r.customName = msg.customName;
          r.customDescription = msg.customDescription;
          r.displayName = msg.customName || r.defaultName;
          r.displayDescription = msg.customDescription || r.defaultDescription;
        }
        const si = state.singleItems.find((i) => i.formKeyString === msg.listKey);
        if (si) {
          si.customName = msg.customName;
          si.customDescription = msg.customDescription;
          si.displayName = msg.customName || si.defaultName;
          si.displayDescription = msg.customDescription || '';
        }
        if (state.selectedSingleItemDetail && state.selectedSingleItemDetail.formKeyString === msg.listKey) {
          state.selectedSingleItemDetail.customName = msg.customName;
          state.selectedSingleItemDetail.customDescription = msg.customDescription;
          state.selectedSingleItemDetail.displayName = msg.customName || state.selectedSingleItemDetail.defaultName;
          state.selectedSingleItemDetail.displayDescription = msg.customDescription || '';
          renderSingleItemDetail();
        }
        if (state.detail && state.detail.summary.formKeyString === msg.listKey) {
          state.detail.summary.customName = msg.customName;
          state.detail.summary.customDescription = msg.customDescription;
          state.detail.summary.displayName = msg.customName || state.detail.summary.defaultName;
          state.detail.summary.displayDescription = msg.customDescription || state.detail.summary.defaultDescription;
          renderDetail();
        }
        if (state.viewMode === 'items') applyItemFilters(false);
        else applyFilters(false);
        showBanner(msg.customName || msg.customDescription ? 'Saved custom text.' : 'Reset to default text.', 2500);
        break;
      }

      case 'tempDataCleared':
        state.cardMedia = {};
        state.cardViewDrawing = {};
        state.cardFailedViews = {};
        state.cardGender = {};
        state.appInfo = msg.appInfo || state.appInfo;
        renderSettingsModal();
        renderGrid();
        renderDetailsPanel();
        break;

      case 'appInfo':
        state.appInfo = msg.appInfo || {};
        if (!$('settingsModal').classList.contains('hidden')) renderSettingsModal();
        break;
    }
  }

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', (ev) => handleHostMessage(ev.data));
  }

  renderFilterBar();
  post('ready');
})();
