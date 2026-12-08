'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const { test } = require('node:test');
const { setImmediate: nextTurn } = require('node:timers/promises');

const page = fs.readFileSync(__dirname + '/configPage.html', 'utf8');
const embyPage = fs.readFileSync(__dirname + '/../../Emby/Emby.Plugins.Moonfin/Pages/moonfin.js', 'utf8');
const hostSource = fs.readFileSync(__dirname + '/host.js', 'utf8');

function pageFunction(source, name) {
    const match = source.match(new RegExp('^( *)function ' + name + '\\([^\\n]*\\) \\{[\\s\\S]*?^\\1\\}', 'm'));
    assert.ok(match, 'missing page function ' + name);
    return match[0];
}

function browser(host, document, fetch, globals = {}) {
    const context = vm.createContext({
        document, fetch, URLSearchParams, TextEncoder, setInterval() {}, clearInterval() {}, scrollTo() {},
        location: { origin: 'https://moonbase.test', pathname: '/admin' }, ...globals,
    });
    context.window = context;
    if (host !== 'Jellyfin') {
        context.moonbaseHost = { name: host, arr: true };
        vm.runInContext(hostSource, context);
    }
    return context;
}

function guidePicker(host, pins, responses) {
    const urls = [];
    const root = { innerHTML: '', querySelectorAll: () => [] };
    const document = { addEventListener() {}, querySelector: () => root };
    const context = browser(host, document, async url => {
        urls.push(url);
        return { ok: true, json: async () => ({ availableGuideGroups: responses.shift() }) };
    }, {
        defaultsState: { active: 'global', profiles: { global: { liveTvSavedFilters: pins } } },
        ApiClient: { getUrl: path => path, ajax: async () => responses.shift() },
        esc: String,
    });
    const section = page.slice(page.indexOf('var guideGroups ='), page.indexOf('// Fills the User defaults form'));
    const discover = vm.runInContext('(function() {' + section + '\nreturn discoverDefaultGuideGroups; })()', context);
    return { urls, async reload() {
        discover();
        await nextTurn();
        return root.innerHTML;
    } };
}

function checked(html, key) {
    const tag = (html.match(/<input[^>]*>/g) || []).find(s => s.includes('data-guide-filter="' + key + '"'));
    assert.ok(tag, 'missing ' + key);
    return tag.includes(' checked');
}

test('Jellyfin retries partial discovery and updates the guide picker', async () => {
    const { reload } = guidePicker('Jellyfin', ['group:Saved'], [
        { partial: true, channels: [] },
        { partial: false, channels: [{ groups: ['News'] }] },
    ]);
    const partial = await reload();
    assert.match(partial, /Reload to retry/);
    assert.equal(checked(partial, 'group:Saved'), true);
    const complete = await reload();
    assert.doesNotMatch(complete, /Reload to retry/);
    assert.equal(checked(complete, 'group:News'), false);
    assert.equal(checked(complete, 'group:Saved'), true);
});

test('Emby keeps saved pins and ignores results from an earlier visit', async () => {
    let resolveOld;
    const old = new Promise(resolve => { resolveOld = resolve; });
    const responses = [old, Promise.resolve({ Items: [{ TagItems: [{ Name: 'Sports' }] }] })];
    const context = vm.createContext({
        guideGroupsVisit: 0, availableDefaultGuideGroups: [], defaultGuideGroupsMessage: '', defaultGuideCategories: [],
        defaultsState: { active: 'global', profiles: { global: { liveTvSavedFilters: ['group:Saved'] } } },
        ApiClient: { getUrl: path => path, ajax: () => responses.shift() }, esc: String,
    });
    vm.runInContext(['updateGuidePinLimit', 'renderDefaultGuideGroups', 'discoverDefaultGuideGroups']
        .map(name => pageFunction(embyPage, name)).join('\n'), context);
    function visit() {
        const root = { innerHTML: '', querySelectorAll: () => [] };
        context.discoverDefaultGuideGroups({ querySelector: () => root }, ++context.guideGroupsVisit);
        return root;
    }
    const previous = visit();
    const current = visit();
    await nextTurn();
    resolveOld({ Items: [{ Tags: ['Old'] }] });
    await nextTurn();
    assert.equal(previous.innerHTML, '');
    assert.equal(checked(current.innerHTML, 'group:Saved'), true);
    assert.equal(checked(current.innerHTML, 'group:Sports'), false);
    assert.doesNotMatch(current.innerHTML, /group:Old/);
});

test('Plex discovers provider groups and Silo keeps saved pins without discovery', async () => {
    const plex = guidePicker('Plex', ['group:Saved'], [['News', 'News']]);
    const html = await plex.reload();
    assert.deepEqual(plex.urls, ['https://moonbase.test/Moonfin/Defaults?includeLiveTvGroups=true']);
    assert.equal(checked(html, 'group:Saved'), true);
    assert.equal((html.match(/data-guide-filter="group:News"/g) || []).length, 1);

    const silo = guidePicker('Silo', ['category:movies'], []);
    assert.equal(checked(await silo.reload(), 'category:movies'), true);
    assert.deepEqual(silo.urls, []);
});

test('the shared pin limit allows replacing a selection at capacity', () => {
    for (const source of [page, embyPage]) {
        const updateGuidePinLimit = vm.runInNewContext(pageFunction(source, 'updateGuidePinLimit') + '\nupdateGuidePinLimit');
        const input = (checked, tooLong = false) => ({ checked, hasAttribute: name => name === 'data-guide-too-long' && tooLong });
        const pinned = Array.from({ length: 1000 }, () => input(true));
        const extra = input(false);
        const tooLong = input(false, true);
        const host = { querySelectorAll: () => [...pinned, extra, tooLong] };

        updateGuidePinLimit(host);
        assert.equal(extra.disabled, true);
        assert.equal(pinned[0].disabled, false);

        pinned[0].checked = false;
        updateGuidePinLimit(host);
        assert.equal(extra.disabled, false);
        assert.equal(tooLong.disabled, true);

        extra.checked = true;
        updateGuidePinLimit(host);
        assert.equal(pinned[0].disabled, true);
        assert.equal(extra.disabled, false);
    }
});

test('Copy Settings offers empty pins only when the source explicitly saved them', () => {
    for (const source of [page, embyPage]) {
        const profiles = { global: { liveTvSavedFilters: [] } };
        const context = vm.createContext({
            actionsState: { copy: { source: profiles, off: {} }, apply: { off: {} } },
            defaultsState: { profiles },
            adminDefaults: () => profiles,
            DEFAULTS_PROFILE_NAMES: ['global'], DEFAULTS_PROFILE_LABELS: { global: 'Global' },
        });
        vm.runInContext(['isSetDefault', 'countSetDefaults', 'profileEntries']
            .map(name => pageFunction(source, name)).join('\n'), context);

        const [copy] = context.profileEntries('copy');
        assert.equal(copy.on, true);
        assert.equal(copy.profile.liveTvSavedFilters, '0 pinned, 0 hidden');
        assert.equal(context.profileEntries('apply')[0].on, false);
        assert.deepEqual(profiles.global.liveTvSavedFilters, []);

        delete profiles.global.liveTvSavedFilters;
        assert.equal(context.profileEntries('copy')[0].on, false);
    }
});

test('the shared pin picker stays out of individual user settings', () => {
    for (const [source, needsView] of [[page, false], [embyPage, true]]) {
        const root = { textContent: '', querySelectorAll() { assert.fail('rendered a shared pin picker for one user'); } };
        const view = { querySelector: () => root };
        const context = vm.createContext({ document: view, defaultsState: { user: { id: 'one' }, active: 'global' } });
        vm.runInContext(pageFunction(source, 'renderDefaultGuideGroups'), context);
        if (needsView) context.renderDefaultGuideGroups(view, {});
        else context.renderDefaultGuideGroups({});
        assert.match(root.textContent, /Everyone on the Global tab/);
    }
});

test('Go preserves a signed-out edit across reload and clears the draft after retry', async () => {
    const storage = new Map();
    const sessionStorage = {
        getItem: key => storage.get(key),
        setItem: (key, value) => storage.set(key, value),
        removeItem: key => storage.delete(key),
    };
    let signedIn = true;
    let pins = ['group:News'];
    const document = { addEventListener() {}, querySelector: () => null, getElementById: () => null };
    function open() {
        const context = browser('Plex', document, async (_, request) => {
            if (!signedIn) return { ok: false, status: 401 };
            if (request.method === 'POST') {
                const config = JSON.parse(request.body);
                assert.equal(config.moonbaseDraftGuidePinKeys, undefined);
                pins = config.DefaultUserSettings.liveTvSavedFilters;
            }
            return { ok: true, json: async () => ({ DefaultUserSettings: { liveTvSavedFilters: pins } }) };
        }, { sessionStorage });
        context.Dashboard.hideLoadingMsg = () => {};
        return context.ApiClient;
    }
    const api = open();
    const edit = await api.getPluginConfiguration();
    const changedPins = ['group:News', 'category:movies'];
    edit.DefaultUserSettings.liveTvSavedFilters = ['category:movies'];
    signedIn = false;
    await assert.rejects(api.updatePluginConfiguration('', edit, changedPins), /401/);

    signedIn = true;
    const reopened = open();
    const restored = await reopened.getPluginConfiguration();
    assert.deepEqual(Array.from(restored.moonbaseDraftGuidePinKeys), changedPins);
    assert.deepEqual(Array.from(restored.DefaultUserSettings.liveTvSavedFilters), ['category:movies']);
    await reopened.updatePluginConfiguration('', restored, changedPins);
    assert.deepEqual(pins, ['category:movies']);
    assert.equal(storage.size, 0);
});
