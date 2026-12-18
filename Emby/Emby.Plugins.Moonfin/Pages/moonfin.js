define(['baseView', 'loading', 'emby-input', 'emby-button', 'emby-checkbox', 'emby-select', 'emby-scroller'], function (BaseView, loading) {
    'use strict';

    var PluginUniqueId = '9a1b2c3d-4e5f-6789-abcd-ef0123456789';

    var RATING_SOURCES = [
        { id: 'tomatoes', label: 'Rotten Tomatoes' },
        { id: 'tomatoes_audience', label: 'RT Audience Score' },
        { id: 'imdb', label: 'IMDb' },
        { id: 'tmdb', label: 'TMDB' },
        { id: 'metacritic', label: 'Metacritic' },
        { id: 'metacriticUser', label: 'Metacritic User' },
        { id: 'stars', label: 'Stars' },
        { id: 'trakt', label: 'Trakt' },
        { id: 'letterboxd', label: 'Letterboxd' },
        { id: 'myAnimeList', label: 'MyAnimeList' },
        { id: 'rogerEbert', label: 'Roger Ebert' }
    ];

    var HOME_ROW_DEFINITIONS = [
        { id: 'resume', label: 'Continue Watching' },
        { id: 'nextup', label: 'Next Up' },
        { id: 'latestmedia', label: 'Recently Added Media' },
        { id: 'collections', label: 'Collections' },
        { id: 'smalllibrarytiles', label: 'My Media' },
        { id: 'recentlyreleased', label: 'Recently Released' }
    ];

    // Quotes too, since the result also goes into attributes.
    function esc(s) {
        var d = document.createElement('div');
        d.textContent = s;
        return d.innerHTML.replace(/"/g, '&quot;').replace(/'/g, '&#39;');
    }

    // Inline SVG icons for the Active Downloads cards. Emby's dashboard doesn't load the Material
    // Icons font, so these use SVG paths rather than font ligatures.
    var SYNC_ICONS = {
        person: 'M12 12c2.21 0 4-1.79 4-4s-1.79-4-4-4-4 1.79-4 4 1.79 4 4 4zm0 2c-2.67 0-8 1.34-8 4v2h16v-2c0-2.66-5.33-4-8-4z',
        memory: 'M15 9H9v6h6V9zm-2 4h-2v-2h2v2zm8-2V9h-2V7c0-1.1-.9-2-2-2h-2V3h-2v2h-2V3H9v2H7c-1.1 0-2 .9-2 2v2H3v2h2v2H3v2h2v2c0 1.1.9 2 2 2h2v2h2v-2h2v2h2v-2h2c1.1 0 2-.9 2-2v-2h2v-2h-2v-2h2zm-4 6H7V7h10v10z',
        speed: 'M20.38 8.57l-1.23 1.85a8 8 0 0 1-.22 7.58H5.07A8 8 0 0 1 15.58 6.85l1.85-1.23A10 10 0 0 0 3.35 19a2 2 0 0 0 1.72 1h13.85a2 2 0 0 0 1.74-1 10 10 0 0 0-.27-10.44zm-9.79 6.84a2 2 0 0 0 2.83 0l5.66-8.49-8.49 5.66a2 2 0 0 0 0 2.83z',
        schedule: 'M11.99 2C6.47 2 2 6.48 2 12s4.47 10 9.99 10C17.52 22 22 17.52 22 12S17.52 2 11.99 2zM12 20c-4.42 0-8-3.58-8-8s3.58-8 8-8 8 3.58 8 8-3.58 8-8 8zm.5-13H11v6l5.25 3.15.75-1.23-4.5-2.67z',
        play: 'M10 16.5l6-4.5-6-4.5v9zM12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 18c-4.41 0-8-3.59-8-8s3.59-8 8-8 8 3.59 8 8-3.59 8-8 8z',
        network: 'M15.9 5c-.17 0-.32.09-.41.23l-.07.15-5.18 11.65c-.16.29-.26.61-.26.96 0 1.11.9 2.01 2.01 2.01.96 0 1.77-.68 1.96-1.59l.01-.03L16.4 5.5c0-.28-.22-.5-.5-.5zM1 9l2 2c2.88-2.88 6.79-4.08 10.53-3.62l1.19-2.68C9.89 3.84 4.74 5.27 1 9zm20 2l2-2c-1.64-1.64-3.55-2.82-5.59-3.57l-.53 2.82c1.5.62 2.9 1.53 4.12 2.75zm-4 4l2-2c-.8-.8-1.7-1.42-2.66-1.89l-.55 2.92c.42.27.83.59 1.21.97zM5 13l2 2c1.13-1.13 2.56-1.79 4.03-2l1.28-2.88c-2.63-.08-5.3.87-7.31 2.88z'
    };

    function syncSvg(key, size, color) {
        var path = SYNC_ICONS[key] || '';
        return '<svg viewBox="0 0 24 24" aria-hidden="true" style="width:' + size + ';height:' + size +
            ';fill:' + (color || 'currentColor') + ';flex-shrink:0;vertical-align:middle;"><path d="' + path + '"/></svg>';
    }

    function formatTime(totalSeconds) {
        if (isNaN(totalSeconds) || !isFinite(totalSeconds) || totalSeconds < 0) return '--:--:--';
        var h = Math.floor(totalSeconds / 3600);
        var m = Math.floor((totalSeconds % 3600) / 60);
        var s = Math.floor(totalSeconds % 60);
        return [h, m > 9 ? m : '0' + m, s > 9 ? s : '0' + s].filter(function (val, i) { return val > 0 || i > 0; }).join(':');
    }

    function syncMetric(iconKey, label, value) {
        return '<div style="display:flex; align-items:center; gap:10px;">' +
            syncSvg(iconKey, '1.4em', 'rgba(255,255,255,0.7)') +
            '<div><div style="color:rgba(255,255,255,0.5);font-size:0.85em;text-transform:uppercase;letter-spacing:1px;">' + label + '</div>' +
            '<div style="font-weight:500;">' + value + '</div></div></div>';
    }

    // Emby's getPluginConfiguration/updatePluginConfiguration serializer uses C# property names
    // (PascalCase) and does NOT honor [JsonPropertyName("camelCase")] on the nested
    // DefaultUserSettings (MoonfinSettingsProfile). The config page reads/writes those defaults in
    // camelCase, so without this every default came back undefined on reload and round-tripped with
    // duplicate Pascal+camel keys on save. Recursively lower-case the first letter of every object
    // key so the defaults are consistently camelCase. No-op if Emby ever does emit camelCase.
    function camelKeysDeep(value) {
        if (Array.isArray(value)) {
            return value.map(camelKeysDeep);
        }
        if (value && typeof value === 'object') {
            var out = {};
            Object.keys(value).forEach(function (k) {
                var camel = k ? k.charAt(0).toLowerCase() + k.slice(1) : k;
                out[camel] = camelKeysDeep(value[k]);
            });
            return out;
        }
        return value;
    }

    function moonfinAuthHeaders() {
        var token = ApiClient.accessToken ? ApiClient.accessToken() : '';
        var headers = { 'Content-Type': 'application/json' };
        if (token) {
            headers['X-Emby-Token'] = token;
        }
        return headers;
    }

    function parseJsonResponse(response) {
        return response.text().then(function (text) {
            var payload = {};
            try {
                payload = text ? JSON.parse(text) : {};
            } catch (e) {
                payload = {};
            }
            if (!response.ok) {
                var error = new Error(payload.error || payload.Error || ('Request failed (' + response.status + ')'));
                error.payload = payload;
                throw error;
            }
            return payload;
        });
    }

    // Ids are the client's wire names for the pinnable tabs.
    var BOTTOM_NAVBAR_TABS = [
        ['search', 'Search'],
        ['libraries', 'Libraries'],
        ['favorites', 'Favorites'],
        ['genres', 'Genres'],
        ['liveTv', 'Live TV'],
        ['discover', 'Discover (Seerr)'],
        ['calendar', 'Calendar'],
        ['folders', 'Folders']
    ];

    function setBottomNavbarTabSelects(view, tabs) {
        var selects = view.querySelectorAll('.bottomNavbarTabSelect');
        for (var i = 0; i < selects.length; i++) {
            var select = selects[i];
            if (!select.options.length) {
                var unset = document.createElement('option');
                unset.value = '';
                unset.textContent = i === 0 ? 'Not set (automatic)' : 'None';
                select.appendChild(unset);
                BOTTOM_NAVBAR_TABS.forEach(function (tab) {
                    var option = document.createElement('option');
                    option.value = tab[0];
                    option.textContent = tab[1];
                    select.appendChild(option);
                });
            }
            setSelectValue(view, '#' + select.id, tabs && tabs[i] ? tabs[i] : '', 'Configured tab');
        }
    }

    // Blank slots are skipped and repeats dropped, the same way the client
    // reads the list. Nothing picked leaves it to each device.
    function getBottomNavbarTabSelects(view) {
        var picked = [];
        var selects = view.querySelectorAll('.bottomNavbarTabSelect');
        for (var i = 0; i < selects.length; i++) {
            var value = selects[i].value;
            if (value && picked.indexOf(value) === -1) picked.push(value);
        }
        return picked.length ? picked : null;
    }

    // The switch says whether a card plays anything, and the mode says which kind. Defaults
    // saved before the mode existed only have the switch.
    function mediaPreviewModeOf(defaults) {
        if (defaults.episodePreviewEnabled === false) return 'off';
        if (defaults.episodePreviewEnabled !== true) return '';
        return defaults.mediaPreviewMode === 'trailer' ? 'trailer' : 'media';
    }

    // The switch says whether Home shows a backdrop, and the style says how. Defaults saved
    // before the style existed only have the switch.
    function homeBackdropStyleOf(defaults) {
        if (defaults.homeBackdropEnabled === false) return 'off';
        if (defaults.homeBackdropEnabled !== true) return '';
        var style = defaults.homeBackdropStyle;
        return style === 'corner' || style === 'top' ? style : 'fullScreen';
    }

    function setSelectValue(view, selector, value, dynamicLabelPrefix) {
        var select = view.querySelector(selector);
        if (!select) return;
        if (value == null || value === '') {
            select.value = '';
            return;
        }
        var normalized = String(value);
        var hasOption = false;
        for (var i = 0; i < select.options.length; i++) {
            if (select.options[i].value === normalized) { hasOption = true; break; }
        }
        if (!hasOption) {
            var option = document.createElement('option');
            option.value = normalized;
            option.textContent = (dynamicLabelPrefix || 'Current value') + ': ' + normalized;
            option.setAttribute('data-dynamic-option', 'true');
            select.appendChild(option);
        }
        select.value = normalized;
    }

    function setNullableBoolSelect(view, selector, value) {
        var select = view.querySelector(selector);
        if (!select) return;
        select.value = value === true ? 'true' : (value === false ? 'false' : '');
    }

    // Defaults whose field is named Default plus the key and holds the value as it is stored.
    var PLAIN_DEFAULTS = {
        text: [
            'dateFormat', 'languageOverride', 'oledMode', 'screensaverTimeout', 'screensaverMaxAgeRating',
            'playerZoomMode', 'maxBitrate', 'maxVideoResolution', 'playbackTimeAboveLeft', 'playbackTimeAboveCenter',
            'playbackTimeAboveRight', 'playbackTimeBelowLeft', 'playbackTimeBelowCenter', 'playbackTimeBelowRight',
            'musicPlaybackTimeDisplay', 'subtitlesFont', 'subtitlesTextColor', 'subtitleTextStrokeColor',
            'subtitlesBackgroundColor', 'nextUpBehavior', 'defaultDownloadQuality'
        ],
        bool: [
            'screensaverEnabled', 'screensaverDuringAudio', 'screensaverRequireRating', 'playlistsGroupByType',
            'showChapterMarkers', 'showDescriptionOnPause', 'osdLockEnabled', 'playerSwipeGestures',
            'liveTvDirectPlayEnabled', 'audioNightMode', 'assDirectPlay', 'pgsDirectPlay', 'subtitlesShadow',
            'subtitlesUseEmbeddedStyles', 'subtitlesUseEmbeddedFontSizes', 'downloadWifiOnly',
            'reportDownloadsAsActivity', 'autoDownloadEnabled', 'autoDownloadBackgroundRefresh', 'seerrHideNsfw'
        ],
        number: [
            'screensaverDimming', 'sleepAfterIdle', 'videoStartDelay', 'subtitlesTextSize', 'subtitlesTextWeight',
            'subtitlesStrokeWidth', 'subtitlesOffsetPosition', 'subtitlesShadowIntensity', 'subtitlesShadowOffset',
            'subtitlesShadowBlur', 'downloadStorageLimitMb', 'autoDownloadKeepUnwatched',
            'autoDownloadDeleteAfterHours'
        ]
    };

    function plainDefaultField(key) {
        return '#Default' + key.charAt(0).toUpperCase() + key.slice(1);
    }

    var PLAYBACK_TIME_OPTIONS = [
        ['none', 'None'], ['elapsed', 'Time elapsed'], ['totalDuration', 'Total duration'],
        ['timeRemaining', 'Time remaining'], ['endsAt', 'Ends at'], ['time', 'Current time']
    ];

    var SUBTITLE_COLORS = [
        ['#FFFFFFFF', 'White'], ['#FFCCCCCC', 'Light Gray'], ['#FF808080', 'Gray'], ['#FF404040', 'Dark Gray'],
        ['#FF000000', 'Black'], ['#FFFFFF00', 'Yellow'], ['#FF00FF00', 'Green'], ['#FF00FFFF', 'Cyan'],
        ['#FF0000FF', 'Blue'], ['#FFFF00FF', 'Magenta'], ['#FFFF0000', 'Red'], ['#FF000080', 'Navy']
    ];
    var SEE_THROUGH_COLORS = [
        ['#00000000', 'Transparent'],
        ['#80000000', 'Semi-Transparent Black'],
        ['#80FFFFFF', 'Semi-Transparent White']
    ];

    function loadPlainDefaults(view, defaults) {
        ['AboveLeft', 'AboveCenter', 'AboveRight', 'BelowLeft', 'BelowCenter', 'BelowRight'].forEach(function(place) {
            fillSelect(view, '#DefaultPlaybackTime' + place, PLAYBACK_TIME_OPTIONS);
        });
        fillSelect(view, '#DefaultSubtitlesTextColor', SUBTITLE_COLORS);
        ['#DefaultSubtitleTextStrokeColor', '#DefaultSubtitlesBackgroundColor'].forEach(function(selector) {
            fillSelect(view, selector, SUBTITLE_COLORS.concat(SEE_THROUGH_COLORS));
        });
        Object.keys(PLAIN_DEFAULTS).forEach(function(kind) {
            PLAIN_DEFAULTS[kind].forEach(function(key) {
                setSelectValue(view, plainDefaultField(key), defaults[key], 'Configured value');
            });
        });
    }

    function collectPlainDefaults(view, defaults) {
        PLAIN_DEFAULTS.text.forEach(function(key) {
            defaults[key] = view.querySelector(plainDefaultField(key)).value || null;
        });
        PLAIN_DEFAULTS.bool.forEach(function(key) {
            defaults[key] = getNullableBoolSelect(view, plainDefaultField(key));
        });
        PLAIN_DEFAULTS.number.forEach(function(key) {
            var value = view.querySelector(plainDefaultField(key)).value;
            defaults[key] = value === '' ? null : Number(value);
        });
    }

    function getNullableBoolSelect(view, selector) {
        var select = view.querySelector(selector);
        if (!select) return null;
        if (select.value === 'true') return true;
        if (select.value === 'false') return false;
        return null;
    }

    // The holidays in seasonal-holidays.json, by id.
    var SEASONAL_HOLIDAYS = [
        ['newYear', "New Year's"],
        ['valentines', "Valentine's Day"],
        ['easter', 'Easter'],
        ['pride', 'Pride'],
        ['halloween', 'Halloween'],
        ['thanksgiving', 'Thanksgiving'],
        ['christmas', 'Christmas'],
        ['lunarNewYear', 'Lunar New Year'],
        ['diwali', 'Diwali']
    ];

    // A ticked box means the holiday shows. The stored list holds the hidden ones.
    function renderSeasonalHolidayChecks(view, hidden) {
        var container = view.querySelector('#DefaultSeasonalRowHolidays');
        if (!container) return;
        var hiddenIds = Array.isArray(hidden) ? hidden : [];
        container.innerHTML = SEASONAL_HOLIDAYS.map(function (holiday) {
            var checked = hiddenIds.indexOf(holiday[0]) === -1 ? ' checked' : '';
            return '<label class="emby-checkbox-label" style="display:block;margin:4px 0;">' +
                '<input type="checkbox" is="emby-checkbox" data-seasonal-holiday="' + holiday[0] + '"' + checked + ' />' +
                '<span>' + esc(holiday[1]) + '</span></label>';
        }).join('');
    }

    function readSeasonalHiddenHolidays(view) {
        var boxes = view.querySelectorAll('#DefaultSeasonalRowHolidays input[data-seasonal-holiday]');
        var hidden = [];
        for (var i = 0; i < boxes.length; i++) {
            if (!boxes[i].checked) hidden.push(boxes[i].getAttribute('data-seasonal-holiday'));
        }
        return hidden.length > 0 ? hidden : null;
    }

    function setNullableIntInput(view, selector, value) {
        var input = view.querySelector(selector);
        if (!input) return;
        input.value = value == null ? '' : String(value);
    }

    function getNullableIntInput(view, selector) {
        var input = view.querySelector(selector);
        if (!input) return null;
        var raw = (input.value || '').trim();
        if (raw === '') return null;
        var parsed = parseInt(raw, 10);
        return isNaN(parsed) ? null : parsed;
    }

    function setNullableRangeInput(view, selectorId, value, unit) {
        var select = view.querySelector(selectorId + '_Set');
        var range = view.querySelector(selectorId);
        var display = view.querySelector(selectorId + '_Val');
        if (!range) return;

        unit = unit || '';

        if (value == null || value === '') {
            if (select) select.value = 'unset';
            range.disabled = true;
            if (display) display.textContent = '--';
        } else {
            if (select) select.value = 'set';
            range.disabled = false;
            range.value = String(value);
            if (display) display.textContent = String(value) + unit;
        }
    }

    function getNullableRangeInput(view, selectorId) {
        var select = view.querySelector(selectorId + '_Set');
        var range = view.querySelector(selectorId);
        if (!range) return null;
        if (select && select.value === 'unset') return null;
        if (range.disabled) return null;
        var parsed = parseInt(range.value, 10);
        return isNaN(parsed) ? null : parsed;
    }

    // The two blur settings are text on the profile, and a JSON number will not
    // deserialize into a string property, so the whole save fails rather than
    // that one value being dropped.
    function getNullableRangeInputAsText(view, selectorId) {
        var parsed = getNullableRangeInput(view, selectorId);
        return parsed == null ? null : String(parsed);
    }

    function bindNullableRangeInput(view, selectorId, unit) {
        var select = view.querySelector(selectorId + '_Set');
        var range = view.querySelector(selectorId);
        var display = view.querySelector(selectorId + '_Val');
        if (!range || !select) return;

        unit = unit || '';

        if (!select.dataset.rangeBound) {
            select.dataset.rangeBound = 'true';
            select.addEventListener('change', function() {
                if (select.value === 'unset') {
                    range.disabled = true;
                    if (display) display.textContent = '--';
                } else {
                    range.disabled = false;
                    if (display) display.textContent = range.value + unit;
                }
            });
        }

        if (!range.dataset.rangeBound) {
            range.dataset.rangeBound = 'true';
            range.addEventListener('input', function() {
                if (display) display.textContent = range.value + unit;
            });
        }
    }

    // ── Tabbed navigation ───────────────────────────────────────────────────

    function initializeAdminTabs(view) {
        if (!view || view.dataset.tabsInitialized === 'true') return;
        view.dataset.tabsInitialized = 'true';

        var brandLogo = view.querySelector('#MoonfinBrandLogo');
        if (brandLogo && !brandLogo.getAttribute('src')) {
            // The asset endpoint needs a token here (an img tag sends none on its own), so build the
            // URL with the current api_key the way Emby serves all of its protected images. Hide the
            // image if it still fails so the text brand shows on its own instead of a broken icon.
            brandLogo.onerror = function () { brandLogo.style.display = 'none'; };
            if (typeof ApiClient !== 'undefined' && ApiClient.getUrl) {
                brandLogo.src = ApiClient.getUrl('Moonfin/Assets/icon.png', { api_key: ApiClient.accessToken() });
            } else {
                brandLogo.style.display = 'none';
            }
        }

        var navItems = Array.prototype.slice.call(view.querySelectorAll('.moonfinNavItem'));
        var panels = Array.prototype.slice.call(view.querySelectorAll('.moonfinTabPanel'));
        if (!navItems.length || !panels.length) return;

        function selectTab(tabId) {
            navItems.forEach(function (item) {
                item.classList.toggle('is-active', item.getAttribute('data-tab') === tabId);
            });
            panels.forEach(function (panel) {
                panel.classList.toggle('is-active', panel.getAttribute('data-tab') === tabId);
            });
            try { window.localStorage.setItem('moonfinAdminActiveTab', tabId); } catch (e) {}
            refreshSaveLabel(view);

            if (tabId === 'syncs') { startSyncsPolling(); } else { stopSyncsPolling(); }
            if (tabId === 'watchParties') { loadWatchPartyRooms(view); }
        }

        // Active Downloads tab: polls the transcodes endpoint every few seconds while the tab is
        // visible so admins can watch client download progress.
        var syncsTimer = null;

        function stopSyncsPolling() {
            if (syncsTimer) { clearInterval(syncsTimer); syncsTimer = null; }
        }

        function startSyncsPolling() {
            loadActiveSyncs();
            if (!syncsTimer) { syncsTimer = setInterval(loadActiveSyncs, 3000); }
        }

        function loadActiveSyncs() {
            var container = view.querySelector('#MoonfinActiveSyncsList');
            var navItem = view.querySelector('.moonfinNavItem[data-tab="syncs"]');
            if (!container || !navItem) { stopSyncsPolling(); return; }
            if (!navItem.classList.contains('is-active')) { return; }

            ApiClient.getJSON(ApiClient.getUrl('Moonfin/Transcodes/Active')).then(function (jobs) {
                if (!jobs || jobs.length === 0) {
                    container.innerHTML = '<div style="padding:16px; text-align:center; color:rgba(255,255,255,0.5);">No active downloads</div>';
                    return;
                }

                var now = new Date().getTime();
                var html = '';
                jobs.forEach(function (job) {
                    var pct = job.CompletionPercentage ? job.CompletionPercentage.toFixed(1) : '0.0';
                    var fps = job.Framerate ? job.Framerate.toFixed(1) : '0.0';

                    var sessionText = 'Unknown session';
                    if (job.UserName || job.DeviceName) {
                        sessionText = esc(job.UserName || 'Unknown user');
                        if (job.DeviceName) { sessionText += ' on ' + esc(job.DeviceName); }
                        if (job.Client) { sessionText += ' · ' + esc(job.Client); }
                    }
                    var sessionBadge = '<span style="background:rgba(255,255,255,0.1); color:#fff; padding:4px 10px; border-radius:12px; font-size:0.85em; margin-right:8px; font-weight:600; display:inline-flex; align-items:center; gap:6px;">' + syncSvg('person', '1.2em') + sessionText + '</span>';
                    var hwBadge = job.IsHardwareAccelerated ? '<span style="background:rgba(82,181,75,0.2); color:#52b54b; padding:4px 10px; border-radius:12px; font-size:0.85em; margin-right:8px; font-weight:600; display:inline-flex; align-items:center; gap:6px;">' + syncSvg('memory', '1.2em') + 'Hardware accelerated</span>' : '';

                    var posText = '--:-- / --:--';
                    if (job.PositionTicks && job.RuntimeTicks) {
                        posText = formatTime(job.PositionTicks / 10000000) + ' / ' + formatTime(job.RuntimeTicks / 10000000);
                    }

                    var speedMult = job.Framerate ? job.Framerate / 24.0 : null;

                    var etaText = '--:--';
                    if (speedMult && speedMult > 0 && job.PositionTicks && job.RuntimeTicks) {
                        var remainingSecs = ((job.RuntimeTicks - job.PositionTicks) / 10000000) / speedMult;
                        etaText = formatTime(remainingSecs);
                    }

                    var speedMultText = speedMult ? '(' + speedMult.toFixed(1) + 'x)' : '';
                    var bitrateText = job.BitRate ? (job.BitRate / 1000000).toFixed(1) + ' Mbps' : 'Unknown';

                    html += '<div style="background:rgba(0,0,0,0.2); border:1px solid rgba(255,255,255,0.05); border-radius:10px; padding:16px; margin-bottom:12px; position:relative; overflow:hidden;">';
                    html += '<div style="font-weight:600; font-size:1.15em; color:#fff; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; max-width:85%; margin-bottom:12px;">' + esc(job.MediaSource || 'Unknown Media') + '</div>';
                    html += '<div style="margin-bottom:16px; display:flex; flex-wrap:wrap; gap:8px;">' + sessionBadge + hwBadge + '</div>';
                    html += '<div style="background:rgba(255,255,255,0.1); border-radius:6px; height:14px; width:100%; overflow:hidden; position:relative;">';
                    html += '<div style="background:#00a4dc; height:100%; width:' + pct + '%; box-shadow:0 0 10px rgba(0,164,220,0.6); transition:width 3s linear;"></div>';
                    html += '<div style="position:absolute; right:8px; top:0; font-size:0.75em; line-height:14px; color:#fff; font-weight:bold; text-shadow:1px 1px 2px #000;">' + pct + '%</div></div>';
                    html += '<div style="display:grid; grid-template-columns:1fr 1fr; gap:16px; font-size:0.95em; margin-top:12px;">';
                    html += syncMetric('speed', 'Speed', fps + ' fps ' + speedMultText);
                    html += syncMetric('schedule', 'ETA', etaText + ' remaining');
                    html += syncMetric('play', 'Position', posText);
                    html += syncMetric('network', 'Bitrate', bitrateText);
                    html += '</div>';
                    html += '<div style="display:flex; justify-content:flex-end; margin-top:12px;">';
                    html += '<button type="button" class="btnCancelSync" data-jobid="' + esc(job.Id) + '" style="background:rgba(211,47,47,0.1); border:1px solid #d32f2f; color:#ff5252; border-radius:6px; padding:8px 20px; cursor:pointer; font-weight:bold;">Cancel</button>';
                    html += '</div></div>';
                });
                container.innerHTML = html;

                var cancelBtns = container.querySelectorAll('.btnCancelSync');
                for (var i = 0; i < cancelBtns.length; i++) {
                    cancelBtns[i].addEventListener('click', function () {
                        var jid = this.getAttribute('data-jobid');
                        if (confirm('Cancel this download?\n\nThis sends a stop to the session. A background download with no controllable client may keep running until it finishes.')) {
                            ApiClient.ajax({ type: 'DELETE', url: ApiClient.getUrl('Moonfin/Transcodes/Active/' + jid) })
                                .then(function () { loadActiveSyncs(); }, function () { loadActiveSyncs(); });
                        }
                    });
                }
            }, function () {
                container.innerHTML = '<div style="padding:16px; text-align:center; color:#ff5252;">Could not load active downloads. The server may be restarting.</div>';
            });
        }

        navItems.forEach(function (item) {
            item.addEventListener('click', function () {
                selectTab(item.getAttribute('data-tab'));
            });
        });

        var syncToggle = view.querySelector('#EnableSettingsSync');
        if (syncToggle) {
            syncToggle.addEventListener('change', function () { updateSyncStatus(view); });
        }

        var saved = null;
        try { saved = window.localStorage.getItem('moonfinAdminActiveTab'); } catch (e) {}
        var validSaved = saved && panels.some(function (p) { return p.getAttribute('data-tab') === saved; });
        selectTab(validSaved ? saved : 'defaults');

        initializeDefaultsCategories(view);
        initializeSettingsSearch(view);
        view.addEventListener('change', function () { applyFieldDependencies(view); });
    }

    // Each heading in a User Defaults subtab folds the settings under it, up to the next
    // heading. A subtab with only one category starts open.
    function initializeDefaultsCategories(view) {
        view.querySelectorAll('.defaultsSubtabPanel').forEach(function (panel) {
            var headings = panel.querySelectorAll(':scope > h4');
            var startOpen = headings.length === 1;
            headings.forEach(function (heading) {
                var category = document.createElement('div');
                category.className = 'moonfinCategory' + (startOpen ? '' : ' is-collapsed');
                var body = document.createElement('div');
                body.className = 'moonfinCategoryBody';
                while (heading.nextSibling && heading.nextSibling.tagName !== 'H4') {
                    body.appendChild(heading.nextSibling);
                }

                var toggle = document.createElement('button');
                toggle.type = 'button';
                toggle.className = 'moonfinCategoryToggle';
                toggle.setAttribute('aria-expanded', String(startOpen));
                while (heading.firstChild) {
                    toggle.appendChild(heading.firstChild);
                }
                heading.appendChild(toggle);
                toggle.addEventListener('click', function () {
                    var collapsed = category.classList.toggle('is-collapsed');
                    toggle.setAttribute('aria-expanded', String(!collapsed));
                });

                panel.insertBefore(category, heading);
                category.appendChild(heading);
                category.appendChild(body);
            });
        });
    }

    function updateSyncStatus(view) {
        var toggle = view.querySelector('#EnableSettingsSync');
        var card = view.querySelector('#MoonfinSyncStatusCard');
        if (toggle && card) {
            card.classList.toggle('is-off', !toggle.checked);
        }
    }

    function initializeSettingsSearch(view) {
        var input = view.querySelector('#MoonfinSettingsSearch');
        if (!input || input.dataset.bound === 'true') return;
        input.dataset.bound = 'true';

        input.addEventListener('keydown', function (e) {
            if (e.key === 'Enter') {
                e.preventDefault();
            }
        });

        var FIELDS = '.inputContainer, .checkboxContainer, .selectContainer';
        // The categories come first, so a section can tell which of its own are left.
        var groups = Array.prototype.slice.call(view.querySelectorAll('.moonfinTabPanel .moonfinCategory'))
            .concat(Array.prototype.slice.call(view.querySelectorAll('.moonfinTabPanel .verticalSection')));

        function headingOf(group) {
            var heading = group && group.querySelector(':scope > h4, :scope > .sectionTitle');
            return heading ? heading.textContent + ' ' : '';
        }

        input.addEventListener('input', function () {
            var words = input.value.toLowerCase().split(/\s+/).filter(Boolean);
            var searching = words.length > 0;
            function matches(text) {
                text = text.toLowerCase();
                return words.every(function (word) { return text.indexOf(word) !== -1; });
            }

            view.classList.toggle('moonfin-searching', searching);
            groups.forEach(function (group) { group.classList.remove('moonfin-hidden-by-search'); });
            // A field also answers to the heading it's under, so "seerr address" finds the address in the Seerr section.
            view.querySelectorAll(FIELDS).forEach(function (field) {
                var text = headingOf(field.closest('.moonfinCategory')) + headingOf(field.closest('.verticalSection')) + field.textContent;
                field.classList.toggle('moonfin-hidden-by-search', !matches(text));
            });
            groups.forEach(function (group) {
                var fields = Array.prototype.slice.call(group.querySelectorAll(FIELDS));
                var left = matches(headingOf(group)) || (fields.length
                    ? fields.some(function (field) { return !field.closest('.moonfin-hidden-by-search'); })
                    : matches(group.textContent));
                group.classList.toggle('moonfin-hidden-by-search', !left);
            });
            // A section can be hidden for other reasons too, and then it isn't a match.
            var shown = groups.some(function (group) { return group.getClientRects().length > 0; });
            view.querySelector('#MoonfinSearchEmpty').textContent = searching && !shown ? 'No settings match.' : '';
        });
    }

    // A rule hides its fields while every parent is set to one of its off values, which are
    // 'false' unless the rule lists others. "Not set" leaves the choice to users, so it never
    // hides anything. A hidden parent counts as off and hides its own fields too, so a rule
    // has to come after the rule that hides its parent.
    var FIELD_DEPENDENCIES = [
        { parent: 'SeerrEnabled', fields: ['SeerrUrl', 'SeerrDisplayName', 'SeerrWebhookBlock', 'DefaultShowSeerrButton', 'DefaultSeerrHeading', 'DefaultSeerrHideNsfw', 'DefaultSeerrShowMissingCollectionItems', 'DefaultShowSeerrAvailabilityBadges', 'DefaultSeerrBadgeStyle', 'DefaultSeerrDiscoveryList', 'DefaultRadarrCalendarShowCinema', 'DefaultRadarrCalendarShowDigital', 'DefaultRadarrCalendarShowPhysical', 'DefaultRadarrCalendarShowDate', 'DefaultRadarrCalendarHideDownloaded', 'DefaultSonarrCalendarShowDate', 'DefaultSonarrCalendarShowEpisodeInfo', 'DefaultSonarrCalendarHideDownloaded', 'DefaultMergeRadarrSonarrCalendars', 'DefaultSeerrRowsSortBy', 'DefaultSeerrRowsSortOrder'] },
        { parent: 'SeerrEnabled', off: ['true'], fields: ['DefaultSeerrOffNote'] },
        { parent: 'SeerrEnabled', fields: ['CalendarAdminsOnly', 'CalendarDaysBack', 'CalendarDaysAhead', 'CalendarCacheMinutes', 'ArrInclude4kServers', 'StuckDownloadNotify', 'StuckDownloadStalledHours', 'DefaultShowCalendarButton', 'DefaultCalendarHeading', 'DefaultCalendarStyle', 'DefaultCalendarWeekStart', 'DefaultCalendarScope', 'DefaultCalendarShowEpisodes', 'DefaultCalendarShowMovies', 'DefaultCalendarLibraryPicker', 'DefaultCalendarIncludeUnmonitored', 'DefaultCalendarShowSpecials', 'DefaultCalendarShowBadges', 'DefaultCalendarColorBy', 'DefaultCalendarImageType', 'DefaultCalendarSpoilerSafe', 'DefaultCalendarSelectAction', 'DefaultCalendarRequestButton', 'DefaultCalendarReminders', 'DefaultCalendarRowSeeAll', 'DefaultShowNextAirDate'] },
        { parent: 'StuckDownloadNotify', fields: ['StuckDownloadStalledHours'] },
        { parent: 'LeavingSoonEnabled', fields: ['LeavingSoonInactiveDays', 'LeavingSoonGraceDays', 'LeavingSoonKeepAdminsOnly', 'LeavingSoonLibraryPicker', 'LeavingSoonRequestsEnabled', 'LeavingSoonDeleteEnabled', 'LeavingSoonDeleteDryRun'] },
        { parent: 'LiveTvDetectIncompleteRecordings', fields: ['LiveTvAutoRecordCompleteShowing', 'LiveTvDeleteIncompleteCopies', 'LiveTvIncompleteThresholdPercent'] },
        { parent: 'MdblistOfficialListsEnabled', fields: ['MdblistOfficialListsMaxItems'] },
        { parent: 'SmartSearchEnabled', fields: ['SmartSearchModel', 'SmartSearchEpisodes'] },
        { parent: 'WatchPartiesEnabled', fields: ['WatchPartyEveryoneControl', 'WatchPartyChat', 'WatchPartyReactions', 'WatchPartyAlerts', 'WatchPartyMaxMembers'] },
        { parent: 'AnimeMarkersEnabled', fields: ['AnimeMarkerRecapLookup', 'AnimeMarkerShowFiller', 'AnimeMarkerMaxAgeDays'] },
        { parent: 'AnimeAudioMarkersEnabled', fields: ['AnimeAudioMarkersMovies', 'AnimeAudioSeparateDualAudio', 'AnimeAudioLabelStyle'] },
        { parent: ['AnimeMarkersEnabled', 'AnimeAudioMarkersEnabled'], fields: ['AnimeMarkerLibraryPicker', 'AnimeAudioTrustSelectedLibraries', 'AnimeMarkerPlacement', 'AnimeMarkerDiagBtn', 'AnimeMarkerPreviewName', 'AnimeMarkerVerboseLogging', 'AnimeMarkerLogBtn'] },
        { parent: 'GamesEnabled', fields: ['GameCoresStatus', 'GameCoresFile', 'GameLibraryPicker', 'GamesRommUrl', 'GamesRommToken', 'GamesRommLibraryId', 'GamesRommTestBtn'] },
        { parent: 'DefaultNavbarPosition', off: ['top', 'left'], fields: ['DefaultBottomNavbarStyle', 'DefaultBottomNavbarTab1'] },
        { parent: 'DefaultNavbarPosition', off: ['left', 'bottom'], fields: ['DefaultTopNavbarStyle'] },
        { parent: 'DefaultNavbarPosition', off: ['top', 'bottom'], fields: ['DefaultSidebarStyle'] },
        { parent: 'DefaultNavbarPosition', off: ['bottom'], fields: ['DefaultNavbarAlwaysExpanded'] },
        { parent: 'DefaultShowShuffleButton', fields: ['DefaultShuffleContentType'] },
        { parent: 'DefaultShowSeerrAvailabilityBadges', fields: ['DefaultSeerrBadgeStyle'] },
        { parent: 'DefaultSeasonalSurprise', off: ['none'], fields: ['DefaultSeasonalDensity', 'DefaultSeasonalFollower'] },
        { parent: 'DefaultLoadingAnimationImage', off: ['none'], fields: ['DefaultLoadingAnimationPosition', 'DefaultLoadingAnimationSize', 'DefaultLoadingAnimationSpeed', 'DefaultShowLoadingAnimationText'] },
        { parent: 'DefaultScreensaverEnabled', fields: ['DefaultScreensaverTimeout', 'DefaultScreensaverDimming', 'DefaultScreensaverDuringAudio', 'DefaultScreensaverMode', 'DefaultScreensaverBackdrop', 'DefaultScreensaverComponent', 'DefaultScreensaverMaxAgeRating', 'DefaultScreensaverRequireRating'] },
        { parent: 'DefaultScreensaverComponent', off: ['none'], fields: ['DefaultScreensaverMovement', 'DefaultScreensaverSize'] },
        { parent: 'DefaultScreensaverMovement', off: ['slow', 'moderate', 'fast', 'ultra'], fields: ['DefaultScreensaverPosition'] },
        { parent: 'DefaultScreensaverBackdrop', off: ['black', 'moonfin', 'calm', 'neonPulse', 'aurora'], fields: ['DefaultScreensaverContentType', 'DefaultScreensaverLibraryPicker', 'DefaultScreensaverCollectionPicker', 'DefaultScreensaverGenrePicker'] },
        { parent: 'DefaultDisplayAudioRows', fields: ['DefaultAudioRowsSortBy', 'DefaultAudioRowsSortOrder'] },
        { parent: 'DefaultDisplayCollectionsRows', fields: ['DefaultCollectionsRowSortBy', 'DefaultCollectionsRowSortOrder', 'DefaultCollectionsRowShowEpisodes'] },
        { parent: 'DefaultDisplayFavoritesRows', fields: ['DefaultFavoritesRowSortBy', 'DefaultFavoritesRowSortOrder'] },
        { parent: 'DefaultDisplayGenresRows', fields: ['DefaultGenresRowSortBy', 'DefaultGenresRowSortOrder', 'DefaultGenresRowItemFilter'] },
        { parent: 'DefaultDisplayPlaylistsRows', fields: ['DefaultPlaylistsRowSortBy', 'DefaultPlaylistsRowSortOrder', 'DefaultPlaylistsRowShowEpisodes'] },
        { parent: 'DefaultDisplayRewatchRow', fields: ['DefaultRewatchSortBy', 'DefaultRewatchIncludeMovies', 'DefaultRewatchIncludeShows', 'DefaultRewatchIncludeCollections'] },
        { parent: 'DefaultDisplaySinceYouWatchedRows', fields: ['DefaultSinceYouWatchedSource', 'DefaultSinceYouWatchedSourceType', 'DefaultSinceYouWatchedSourceItem', 'DefaultSinceYouWatched1Enabled', 'DefaultSinceYouWatched2Enabled', 'DefaultSinceYouWatched3Enabled', 'DefaultSinceYouWatched4Enabled', 'DefaultSinceYouWatched5Enabled'] },
        { parent: 'DefaultSinceYouWatchedSource', off: ['online'], fields: ['DefaultSinceYouWatchedIncludeWatched'] },
        { parent: 'DefaultDisplayStudiosRows', fields: ['DefaultStudiosRowSortBy', 'DefaultStudiosRowSortOrder'] },
        { parent: 'DefaultMediaBarMode', off: ['off'], fields: ['DefaultMediaBarContentType', 'DefaultMediaBarItemCount', 'DefaultMediaBarSourceType', 'DefaultMediaBarSortOrder', 'DefaultMediaBarNewReleaseBanner', 'DefaultMediaBarNewReleaseDays', 'DefaultMediaBarNewReleaseKinds', 'DefaultMediaBarNewMovieDays', 'DefaultMediaBarNewMovieDetail', 'DefaultMediaBarFollowedFirst', 'DefaultCollectionPickerSection', 'DefaultLibraryPickerSection', 'DefaultGenrePicker', 'DefaultMediaBarAutoAdvance', 'DefaultMediaBarOpacity', 'DefaultMediaBarOverlayColor', 'DefaultMediaBarRowPeek', 'DefaultMediaBarTrailerPreview'] },
        { parent: 'DefaultMediaBarMode', off: ['off', 'bookshelf', 'aya'], fields: ['DefaultMediaBarRatingsHeading', 'DefaultMediaBarMdblistEnabled', 'DefaultMediaBarMdblistRatingSourcesList', 'DefaultMediaBarMdblistShowRatingNames', 'DefaultMediaBarMdblistShowRatingBadges'] },
        { parent: 'DefaultMediaBarAutoAdvance', fields: ['DefaultMediaBarIntervalMs'] },
        { parent: 'DefaultDetailsBackdropEnabled', fields: ['DefaultDetailsBackdropShuffle', 'DefaultDetailsBackdropIntervalMs'] },
        { parent: 'DefaultMediaBarContentType', off: ['movies'], fields: ['DefaultMediaBarFollowedFirst'] },
        { parent: 'DefaultMediaBarNewReleaseBanner', fields: ['DefaultMediaBarNewReleaseKinds'] },
        { parent: 'DefaultMediaBarTrailerPreview', fields: ['DefaultMediaBarTrailerAudio', 'DefaultTrailerVolume', 'DefaultMediaBarTrailerCaptions'] },
        { parent: 'DefaultHomeRowsStyle', off: ['v1'], fields: ['DefaultModernCardsOnMyMediaRow', 'DefaultModernHomeRowsPadding'] },
        { parent: 'DefaultHomeRowsStyle', off: ['v2', 'carousel'], fields: ['DefaultClassicHomeRowsPadding', 'DefaultHomeRowInfoOverlay', 'DefaultHomeImageTypeContinueWatching', 'DefaultHomeRowsImageTypeOverride'] },
        { parent: 'DefaultHomeRowsImageTypeOverride', fields: ['DefaultHomeRowsImageType'] },
        { parent: 'DefaultHomeRowsImageTypeOverride', off: ['true'], fields: ['DefaultHomeRowImageTypesSection'] },
        { parent: 'DefaultMediaPreviewMode', off: ['off'], fields: ['DefaultPreviewAudioEnabled'] },
        { parent: 'DefaultDetailScreenStyle', off: ['modern', 'spotlight', 'nouveau', 'minimalist', 'stage', 'premiere', 'quickLook', 'frost'], fields: ['DefaultDetailUseSeriesThumbnails'] },
        { parent: 'DefaultDetailScreenStyle', off: ['classic', 'spotlight', 'nouveau', 'minimalist', 'stage', 'premiere', 'quickLook', 'frost'], fields: ['DefaultDetailExpandedTabs'] },
        { parent: 'DefaultThemeMusicEnabled', fields: ['DefaultThemeMusicVolume', 'DefaultThemeMusicOnHomeRows', 'DefaultThemeMusicLoop'] },
        { parent: 'DefaultSubtitleMode', off: ['none'], fields: ['DefaultDefaultSubtitleLanguage', 'DefaultFallbackSubtitleLanguage', 'DefaultPreferSdhSubtitles', 'DefaultPreferTextSubtitles', 'DefaultPreferExternalSubtitles'] },
        { parent: 'DefaultSubtitlesShadow', fields: ['DefaultSubtitlesShadowIntensity', 'DefaultSubtitlesShadowOffset', 'DefaultSubtitlesShadowBlur'] },
        { parent: 'DefaultAutoDownloadEnabled', fields: ['DefaultAutoDownloadKeepUnwatched', 'DefaultAutoDownloadDeleteAfterHours', 'DefaultAutoDownloadBackgroundRefresh'] },
        { parent: 'DefaultSegmentActionOutro', off: ['doNothing', 'skip'], fields: ['DefaultReplaceSkipOutroWithNextUp'] },
        { parent: ['DefaultSegmentActionIntro', 'DefaultSegmentActionRecap', 'DefaultSegmentActionPreview', 'DefaultSegmentActionCommercial', 'DefaultSegmentActionOutro'], off: ['doNothing', 'skip'], fields: ['DefaultMediaSegmentAutoHide'] },
        { parent: 'DefaultCinemaModeEnabled', fields: ['DefaultCinemaModeEpisodesEnabled'] }
    ];

    // The whole row a field sits in. A checkbox inside a grouped list hides with its group.
    function dependentFieldBlock(el) {
        var block = el.closest('.inputContainer, .checkboxContainer') || el;
        return (block.parentElement && block.parentElement.closest('.inputContainer')) || block;
    }

    function isDependencyParentOff(el, offValues, hiddenBlocks) {
        if (hiddenBlocks.indexOf(dependentFieldBlock(el)) !== -1) return true;
        var value = el.type === 'checkbox' ? String(el.checked) : el.value;
        return offValues.indexOf(value) !== -1;
    }

    function applyFieldDependencies(view) {
        var hiddenBlocks = [];
        FIELD_DEPENDENCIES.forEach(function (rule) {
            var off = [].concat(rule.parent).every(function (id) {
                var el = view.querySelector('#' + id);
                return !!el && isDependencyParentOff(el, rule.off || ['false'], hiddenBlocks);
            });
            if (!off) return;
            rule.fields.forEach(function (id) {
                var el = view.querySelector('#' + id);
                var block = el && dependentFieldBlock(el);
                if (block && hiddenBlocks.indexOf(block) === -1) hiddenBlocks.push(block);
            });
        });
        view.querySelectorAll('.moonfin-hidden-by-parent').forEach(function (block) {
            if (hiddenBlocks.indexOf(block) === -1) block.classList.remove('moonfin-hidden-by-parent');
        });
        hiddenBlocks.forEach(function (block) {
            block.classList.add('moonfin-hidden-by-parent');
        });
    }

    // Leaves only what holds a set value, across every subtab at once. It isn't redone while the admin is
    // editing, so clearing a setting doesn't make it vanish from under them.
    function applyOnlySet(view) {
        var panel = view.querySelector('.moonfinTabPanel[data-tab="defaults"]');
        var only = view.querySelector('#DefaultsOnlySet').checked;
        panel.classList.toggle('is-only-set', only);
        var set = [];
        (only ? setFieldIds(defaultsState.profiles[defaultsState.active]) : []).forEach(function (id) {
            // These two settings spread over several fields, so only the ones holding a value count.
            var parts = id === 'DefaultSegmentActionIntro' ? SEGMENT_TYPES.map(segmentActionSelector).join(', ')
                : id === 'DefaultHomeRowImageTypes' ? '#DefaultHomeRowImageTypes select' : '';
            var fields = Array.prototype.slice.call(view.querySelectorAll(parts || '#' + id));
            set = set.concat(parts ? fields.filter(function (field) { return field.value; }) : fields);
        });
        panel.querySelectorAll('.defaultsSubtabPanel > *, .moonfinCategoryBody > *, .moonfinCategoryBody .inputContainer, .moonfinCategoryBody .checkboxContainer, .moonfinCategoryBody .selectContainer').forEach(function (block) {
            var holds = set.some(function (el) { return block.contains(el); });
            block.classList.toggle('moonfin-hidden-by-filter', only && !holds);
        });
        view.querySelector('#DefaultsNothingSet').textContent = only && !set.length ? 'Nothing is set here yet.' : '';
    }

    // ── Pickers ─────────────────────────────────────────────────────────────

    var librariesRequest = null;

    // Every picker asks at once when the page loads, so they share one request. Emby leaves the
    // libraries an admin hid from their own home out of their views, so the media folders fill
    // those in.
    function loadLibraries() {
        if (!librariesRequest) {
            var done = function () { librariesRequest = null; };
            librariesRequest = Promise.all([
                ApiClient.getUserViews(ApiClient.getCurrentUserId()),
                ApiClient.getJSON(ApiClient.getUrl('Library/MediaFolders')).catch(function () { return {}; })
            ]).then(function (results) {
                var views = results[0].Items || [];
                return views.concat((results[1].Items || []).filter(function (folder) {
                    return !views.some(function (view) { return view.Id === folder.Id; });
                }));
            });
            librariesRequest.then(done, done);
        }
        return librariesRequest;
    }

    // Saving reads the ticked rows back, so a saved library that isn't in the list still needs
    // a row or it would be dropped.
    function withSavedLibraries(shown, libraries, selectedIds) {
        var missing = selectedIds.filter(function (id) {
            return !shown.some(function (item) { return item.Id === id; });
        });
        return shown.concat(missing.map(function (id) {
            return libraries.find(function (item) { return item.Id === id; })
                || { Id: id, Name: 'Library not found (' + id + ')', CollectionType: 'saved earlier' };
        }));
    }

    function showLibrariesFailed(picker) {
        picker.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">Couldn\'t load the libraries. What was saved here stays as it is.</div>';
    }

    // Empties a picker while its rows load. It only counts as edited once the admin changes something in it.
    function startPicker(view, selector) {
        var picker = view.querySelector(selector);
        if (!picker) return null;
        if (!picker.dataset.edited) {
            var edited = function () { picker.dataset.edited = 'true'; };
            picker.addEventListener('input', edited);
            picker.addEventListener('change', edited);
        }
        picker.dataset.edited = 'false';
        picker.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">Loading...</div>';
        return picker;
    }

    // An untouched picker keeps what was saved, since it may still be loading or not list all of it.
    function pickedIn(view, selector, saved) {
        var picker = view.querySelector(selector);
        if (!picker || picker.dataset.edited !== 'true') return saved;
        return Array.prototype.map.call(picker.querySelectorAll('input:checked'), function (cb) {
            return cb.dataset.id || cb.dataset.value;
        }).filter(Boolean);
    }

    function loadGameLibraryPicker(view, selectedIds) {
        loadLibraryPicker(view, '#GameLibraryPicker', 'gameLibraryCb', selectedIds);
    }

    function loadRommLibraryPicker(view, selectedId) {
        var select = view.querySelector('#GamesRommLibraryId');
        if (!select) return;
        var saved = selectedId ? [selectedId] : [];
        function fill(items, value) {
            select.innerHTML = '<option value="">None</option>' + items.map(function (item) {
                return '<option value="' + esc(item.Id) + '">' + esc(item.Name || 'Untitled') + '</option>';
            }).join('');
            select.value = value;
        }
        // Holds the saved pick while the list loads, or if it never does.
        fill(saved.map(function (id) { return { Id: id, Name: 'Saved library' }; }), selectedId);
        loadLibraries().then(function (libraries) {
            fill(withSavedLibraries(libraries, libraries, saved), select.value);
        }).catch(function () {});
    }

    // Has the server try what's typed in, and writes how it went next to the button.
    function bindTest(view, buttonId, statusId, path, readBody, describe) {
        var button = view.querySelector(buttonId);
        button.addEventListener('click', function () {
            var statusEl = view.querySelector(statusId);
            statusEl.textContent = 'Checking...';
            button.disabled = true;
            fetch(ApiClient.serverAddress() + path, {
                method: 'POST',
                headers: moonfinAuthHeaders(),
                body: JSON.stringify(readBody())
            })
                .then(parseJsonResponse)
                .then(function (result) {
                    statusEl.textContent = result.ok === false ? result.error || 'The test failed.' : describe(result);
                })
                .catch(function (error) {
                    statusEl.textContent = 'The test failed. ' + (error && error.message ? error.message : '');
                })
                .finally(function () { button.disabled = false; });
        });
    }

    function describePushTest(result) {
        if (!result.pushEnabled) return 'Push is off, because the relay is switched off and there\'s no service account.';
        var devices = result.devices || [];
        if (!devices.length) return 'You have no phone to send it to yet. Sign in to Moonfin on one, allow notifications there and try again.';
        var failed = devices.filter(function (device) { return !device.ok; });
        return 'Sent to ' + (devices.length - failed.length) + ' of your ' + plural(devices.length, 'device') + '.' + failed.map(function (device) {
            return ' ' + device.platform + ': ' + (device.dead ? 'this device no longer takes push, so it was removed.' : device.error || 'failed.');
        }).join('');
    }

    function initConnectionTests(view) {
        bindTest(view, '#SeerrTestBtn', '#SeerrTestStatus', '/Moonfin/Seerr/Test', function () {
            return { url: view.querySelector('#SeerrUrl').value.trim() };
        }, function (result) {
            return 'Connected to Seerr' + (result.version ? ' ' + result.version : '') + '.';
        });
        bindTest(view, '#TmdbTestBtn', '#TmdbTestStatus', '/Moonfin/Tmdb/Test', function () {
            return { key: view.querySelector('#TmdbApiKey').value.trim() };
        }, function () {
            return 'TMDB accepts this key.';
        });
        bindTest(view, '#PushTestBtn', '#PushTestStatus', '/Moonfin/Notifications/Test', function () { return {}; }, describePushTest);
        bindTest(view, '#GamesRommTestBtn', '#GamesRommStatus', '/Moonfin/Games/Romm/Test', function () {
            return {
                url: view.querySelector('#GamesRommUrl').value.trim(),
                token: view.querySelector('#GamesRommToken').value.trim()
            };
        }, function (result) {
            return 'Connected to RomM' + (result.version ? ' ' + result.version : '') + '. ' +
                result.supportedPlatformCount + ' of its ' + result.platformCount + ' platforms play in Moonfin, with ' +
                result.supportedRomCount + ' games between them.';
        });
    }

    // The Leaving Soon deletion requests queue. root is where the page's elements are looked up.
    function leavingSoonCall(type, path, body) {
        return ApiClient.ajax({
            type: type,
            url: ApiClient.getUrl('Moonfin/LeavingSoon/' + path),
            data: body ? JSON.stringify(body) : undefined,
            contentType: 'application/json',
            dataType: 'json'
        });
    }

    // What a failed call said, from the JSON error every route answers with.
    function leavingSoonErrorText(err) {
        if (err && typeof err.json === 'function') {
            return err.json().then(function (body) { return (body && body.error) || 'The request failed.'; }, function () { return 'The request failed.'; });
        }
        return Promise.resolve('The request failed.');
    }

    function leavingSoonLocalInput(date) {
        function pad(n) { return (n < 10 ? '0' : '') + n; }
        return date.getFullYear() + '-' + pad(date.getMonth() + 1) + '-' + pad(date.getDate()) + 'T' + pad(date.getHours()) + ':' + pad(date.getMinutes());
    }

    function leavingSoonElement(tag, text, style) {
        var el = document.createElement(tag);
        if (text) { el.textContent = text; }
        if (style) { el.setAttribute('style', style); }
        return el;
    }

    function leavingSoonButton(label, onClick, danger) {
        var button = leavingSoonElement('button', label, 'margin:4px 8px 4px 0;padding:6px 14px;cursor:pointer;border-radius:4px;border:1px solid ' + (danger ? '#d32f2f' : 'rgba(128,128,128,0.6)') + ';background:transparent;color:' + (danger ? '#ff5252' : 'inherit') + ';');
        button.type = 'button';
        button.addEventListener('click', onClick);
        return button;
    }

    function loadLeavingSoonRequests(root) {
        var list = root.querySelector('#LeavingSoonRequestsList');
        var message = root.querySelector('#LeavingSoonRequestsMessage');
        var filter = root.querySelector('#LeavingSoonRequestFilter');
        if (!list || !filter) { return Promise.resolve(); }
        // The queue sits inside the settings form, where Enter in a date or note would save the settings.
        list.onkeydown = function (e) { if (e.key === 'Enter' && e.target.tagName === 'INPUT') { e.preventDefault(); } };
        message.textContent = '';

        return leavingSoonCall('GET', 'Requests' + (filter.value ? '?status=' + encodeURIComponent(filter.value) : '')).then(function (data) {
            var requests = (data && data.requests) || [];
            list.textContent = '';
            if (requests.length === 0) {
                list.appendChild(leavingSoonElement('div', 'No requests here.', 'padding:8px;opacity:0.7;'));
                return;
            }
            requests.forEach(function (request) { list.appendChild(renderLeavingSoonRequest(root, request)); });
        }, function (err) {
            return leavingSoonErrorText(err).then(function (text) { message.textContent = text; });
        });
    }

    function renderLeavingSoonRequest(root, request) {
        var card = leavingSoonElement('div', null, 'border:1px solid rgba(128,128,128,0.3);border-radius:6px;padding:12px;margin-bottom:10px;');
        var title = request.itemName + (request.year ? ' (' + request.year + ')' : '') + ' - ' + request.type;
        card.appendChild(leavingSoonElement('div', title, 'font-weight:600;'));
        card.appendChild(leavingSoonElement('div', 'Requested by ' + request.userName + ' on ' + new Date(request.createdAt).toLocaleString() + ' - ' + request.status, 'opacity:0.8;font-size:0.9em;'));
        card.appendChild(leavingSoonElement('div', request.reason, 'margin:6px 0;white-space:pre-wrap;word-break:break-word;'));

        var message = root.querySelector('#LeavingSoonRequestsMessage');
        function act(path, body) {
            message.textContent = '';
            return leavingSoonCall('POST', 'Requests/' + encodeURIComponent(request.id) + '/' + path, body || {}).then(function () {
                return loadLeavingSoonRequests(root);
            }, function (err) {
                return leavingSoonErrorText(err).then(function (text) { message.textContent = text; });
            });
        }

        if (request.status === 'pending') {
            var graceInput = root.querySelector('#LeavingSoonGraceDays');
            var grace = parseInt(graceInput && graceInput.value, 10) || 14;
            var date = document.createElement('input');
            date.type = 'datetime-local';
            date.value = leavingSoonLocalInput(new Date(Date.now() + grace * 86400000));
            date.setAttribute('style', 'margin-right:8px;');
            var note = document.createElement('input');
            note.type = 'text';
            note.maxLength = 1000;
            note.placeholder = 'Note for the user (optional)';
            note.setAttribute('style', 'margin-right:8px;');
            card.appendChild(leavingSoonElement('div', 'Delete on (your local time):', 'font-size:0.9em;margin-top:6px;'));
            card.appendChild(date);
            card.appendChild(leavingSoonButton('Approve', function () {
                var when = date.value ? new Date(date.value) : null;
                act('Approve', { deleteAt: when && !isNaN(when.getTime()) ? when.toISOString() : null });
            }, false));
            card.appendChild(note);
            card.appendChild(leavingSoonButton('Reject', function () { act('Reject', { note: note.value }); }, true));
        } else if (request.status === 'scheduled') {
            card.appendChild(leavingSoonElement('div', 'Deletes on ' + new Date(request.deleteAt).toLocaleString(), 'margin:6px 0;'));
            card.appendChild(leavingSoonButton('Cancel schedule', function () { act('Cancel'); }, true));
        } else {
            if (request.adminNote) { card.appendChild(leavingSoonElement('div', 'Note: ' + request.adminNote, 'opacity:0.8;')); }
            if (request.result) { card.appendChild(leavingSoonElement('div', request.result, 'opacity:0.8;')); }
            if (request.error) { card.appendChild(leavingSoonElement('div', request.error, 'color:#ff5252;')); }
        }

        if (request.status === 'scheduled' && request.result) {
            card.appendChild(leavingSoonElement('div', request.result, 'opacity:0.8;'));
        }
        return card;
    }

    // collectionTypes, when given, leaves out libraries of other kinds; one already ticked stays so saving never drops it.
    function loadLibraryPicker(view, pickerSelector, checkboxClass, selectedIds, collectionTypes) {
        var picker = startPicker(view, pickerSelector);
        if (!picker) return;
        loadLibraries().then(function (libraries) {
            var items = withSavedLibraries(libraries.filter(function (item) {
                return !collectionTypes || collectionTypes.indexOf(item.CollectionType || 'mixed') !== -1;
            }), libraries, selectedIds);
            if (items.length === 0) {
                picker.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">No libraries found.</div>';
                return;
            }
            var html = '';
            for (var i = 0; i < items.length; i++) {
                var item = items[i];
                var isChecked = selectedIds.indexOf(item.Id) !== -1;
                html += '<label style="display:flex;align-items:center;gap:8px;padding:6px 8px;border-radius:4px;cursor:pointer;' + (isChecked ? 'background:rgba(82,181,75,0.15);' : '') + '">' +
                    '<input type="checkbox" class="' + checkboxClass + '" data-id="' + esc(item.Id) + '"' + (isChecked ? ' checked' : '') + ' style="width:16px;height:16px;">' +
                    '<div style="flex:1;min-width:0;"><div style="font-size:0.9em;color:rgba(128,128,128,0.9);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">' + esc(item.Name || 'Untitled') + '</div>' +
                    '<div style="font-size:0.75em;color:rgba(128,128,128,0.4);">' + esc(item.CollectionType || 'mixed') + '</div></div></label>';
            }
            picker.innerHTML = html;
        }).catch(function () {
            showLibrariesFailed(picker);
        });
    }

    function loadAdminCollectionPicker(view, selectedIds) {
        var picker = startPicker(view, '#DefaultCollectionPicker');
        if (!picker) return;
        // A profile switch can refill the form before this answers, and its rows would belong to the old profile.
        var generation = defaultsState.generation;
        var userId = ApiClient.getCurrentUserId();
        ApiClient.getItems(userId, {
            userId: userId,
            includeItemTypes: 'BoxSet,Playlist',
            sortBy: 'SortName',
            sortOrder: 'Ascending',
            recursive: true,
            fields: 'PrimaryImageAspectRatio',
            imageTypeLimit: 1,
            enableImageTypes: 'Primary'
        }).then(function (result) {
            if (generation !== defaultsState.generation) return;
            var items = result.Items || [];
            if (items.length === 0) {
                picker.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">No collections or playlists found.</div>';
                return;
            }
            var html = '';
            var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
            for (var i = 0; i < items.length; i++) {
                var item = items[i];
                var isChecked = selectedIds.indexOf(item.Id) !== -1;
                var typeBadge = item.Type === 'BoxSet' ? 'Collection' : 'Playlist';
                var posterUrl = '';
                if (item.ImageTags && item.ImageTags.Primary) {
                    posterUrl = serverUrl + '/Items/' + item.Id + '/Images/Primary?maxWidth=40&quality=80&tag=' + item.ImageTags.Primary;
                }
                html += '<label style="display:flex;align-items:center;gap:8px;padding:6px 8px;border-radius:4px;cursor:pointer;' + (isChecked ? 'background:rgba(0,164,220,0.1);' : '') + '">' +
                    '<input type="checkbox" class="adminCollectionCb" data-id="' + item.Id + '"' + (isChecked ? ' checked' : '') + ' style="accent-color:#00a4dc;width:16px;height:16px;">' +
                    (posterUrl ? '<img src="' + posterUrl + '" style="width:32px;height:32px;border-radius:3px;object-fit:cover;">' : '<div style="width:32px;height:32px;border-radius:3px;background:rgba(128,128,128,0.08);"></div>') +
                    '<div style="flex:1;min-width:0;"><div style="font-size:0.9em;color:rgba(128,128,128,0.9);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">' + esc(item.Name || 'Untitled') + '</div>' +
                    '<div style="font-size:0.78em;color:rgba(128,128,128,0.4);">' + typeBadge + '</div></div></label>';
            }
            picker.innerHTML = html;
        });
    }

    // The pickers behind Kids Mode's My Shows, My Movies and My Games. Each fetch resolves to rows of id, name, meta and poster, and a null poster leaves the art out.
    var KIDS_PICKERS = [
        { key: 'kidsModeShowIds', id: 'DefaultKidsModeShow', noun: 'show', row: 'kidsShowRow', cb: 'adminKidsShowCb', fetch: function () { return kidsItemRows('Series'); } },
        { key: 'kidsModeMovieIds', id: 'DefaultKidsModeMovie', noun: 'movie', row: 'kidsMovieRow', cb: 'adminKidsMovieCb', fetch: function () { return kidsItemRows('Movie'); } },
        { key: 'kidsModeGameIds', id: 'DefaultKidsModeGame', noun: 'game', row: 'kidsGameRow', cb: 'adminKidsGameCb', fetch: kidsGameRows }
    ];

    function filterKidsPicker(view, p) {
        var list = view.querySelector('#' + p.id + 'Ids');
        var term = (view.querySelector('#' + p.id + 'Search').value || '').trim().toLowerCase();
        var rows = list.querySelectorAll('.' + p.row);
        var visible = Array.prototype.filter.call(rows, function (row) {
            var match = !term || row.dataset.name.indexOf(term) !== -1;
            row.style.display = match ? 'flex' : 'none';
            return match;
        });
        var all = list.querySelector('.kidsSelectAllCb');
        if (all) {
            all.disabled = !visible.length;
            all.checked = visible.length > 0 && visible.every(function (row) { return row.querySelector('.' + p.cb).checked; });
        }
        var picked = list.querySelectorAll('.' + p.cb + ':checked').length;
        view.querySelector('#' + p.id + 'Count').textContent = rows.length
            ? (picked ? plural(picked, p.noun) + ' picked.' : noKidsPickText(p.noun))
            : '';
    }

    // An empty pick only means everything at the bottom of the chain. Anywhere else it follows the next layer up.
    function noKidsPickText(noun) {
        if (defaultsState.active !== 'global') return 'None picked here, so it follows ' + (defaultsState.user ? 'All devices' : 'Global') + '.';
        return defaultsState.user ? 'None picked here, so it follows the defaults for everyone.' : 'None picked, so every ' + noun + ' counts.';
    }

    function kidsItemRows(type) {
        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        var userId = ApiClient.getCurrentUserId();
        return ApiClient.getItems(userId, {
            includeItemTypes: type,
            sortBy: 'SortName',
            sortOrder: 'Ascending',
            recursive: true,
            fields: 'ProductionYear,OfficialRating',
            imageTypeLimit: 1,
            enableImageTypes: 'Primary'
        }).then(function (result) {
            return (result.Items || []).map(function (item) {
                return {
                    id: item.Id,
                    name: item.Name,
                    meta: [item.ProductionYear, item.OfficialRating].filter(Boolean).join(', '),
                    poster: item.ImageTags && item.ImageTags.Primary
                        ? serverUrl + '/Items/' + item.Id + '/Images/Primary?maxWidth=40&quality=80&tag=' + item.ImageTags.Primary
                        : ''
                };
            });
        });
    }

    // Every game in every game library, by title. A library that fails to answer just adds none.
    function kidsGameRows() {
        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        function getJson(path) {
            return fetch(serverUrl + path, { headers: moonfinAuthHeaders() }).then(function (r) {
                if (!r.ok) throw new Error(r.status);
                return r.json();
            });
        }
        return getJson('/Moonfin/Games/Libraries').then(function (libraries) {
            return Promise.all((libraries || []).map(function (library) {
                return getJson('/Moonfin/Games/' + encodeURIComponent(library.id) + '/Games').catch(function () { return []; });
            }));
        }).then(function (lists) {
            var seen = {};
            return [].concat.apply([], lists).filter(function (game) {
                return !seen[game.id] && (seen[game.id] = true);
            }).sort(function (a, b) {
                return (a.title || '').localeCompare(b.title || '');
            }).map(function (game) {
                return { id: game.id, name: game.title, meta: game.system, poster: null };
            });
        });
    }

    // Every row the admin can see, the picked ones first, so a long library still opens on the pick.
    function loadKidsPicker(view, p, selectedIds) {
        var list = startPicker(view, '#' + p.id + 'Ids');
        var search = view.querySelector('#' + p.id + 'Search');
        if (!list) return;
        if (search.dataset.bound !== 'true') {
            search.dataset.bound = 'true';
            search.addEventListener('input', function () { filterKidsPicker(view, p); });
            search.addEventListener('keydown', function (e) { if (e.key === 'Enter') e.preventDefault(); });
            list.addEventListener('change', function (e) {
                if (e.target.classList.contains('kidsSelectAllCb')) {
                    Array.prototype.forEach.call(list.querySelectorAll('.' + p.row), function (row) {
                        if (row.style.display !== 'none') row.querySelector('.' + p.cb).checked = e.target.checked;
                    });
                }
                filterKidsPicker(view, p);
            });
        }
        filterKidsPicker(view, p);
        var generation = defaultsState.generation;
        p.fetch().catch(function () { return []; }).then(function (rows) {
            if (generation !== defaultsState.generation) return;
            var picked = Object.create(null);
            selectedIds.forEach(function (id) { picked[id] = true; });
            rows.sort(function (a, b) { return !!picked[b.id] - !!picked[a.id]; });
            if (rows.length === 0) {
                list.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">No ' + p.noun + 's found.</div>';
                return;
            }
            list.innerHTML = '<label style="display:flex;align-items:center;gap:8px;padding:6px 8px;border-radius:4px;cursor:pointer;font-size:0.9em;border-bottom:1px solid rgba(128,128,128,0.2);">' +
                '<input type="checkbox" class="kidsSelectAllCb" style="accent-color:#00a4dc;width:16px;height:16px;">Select all</label>' +
                rows.map(function (row) {
                    var isChecked = !!picked[row.id];
                    var art = row.poster == null ? ''
                        : row.poster ? '<img loading="lazy" alt="" src="' + row.poster + '" style="width:32px;height:48px;border-radius:3px;object-fit:cover;">'
                        : '<div style="width:32px;height:48px;border-radius:3px;background:rgba(128,128,128,0.08);"></div>';
                    return '<label class="' + p.row + '" data-name="' + esc((row.name || '').toLowerCase()) + '" style="display:flex;align-items:center;gap:8px;padding:6px 8px;border-radius:4px;cursor:pointer;">' +
                        '<input type="checkbox" class="' + p.cb + '" data-id="' + esc(row.id) + '"' + (isChecked ? ' checked' : '') + ' style="accent-color:#00a4dc;width:16px;height:16px;">' + art +
                        '<div style="flex:1;min-width:0;"><div style="font-size:0.9em;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">' + esc(row.name || 'Untitled') + '</div>' +
                        '<div style="font-size:0.78em;color:rgba(128,128,128,0.8);">' + esc(row.meta) + '</div></div></label>';
                }).join('');
            filterKidsPicker(view, p);
        });
    }

    // Every user but the child being edited, with a title the child knows them by. Typing a title picks the row.
    function loadKidsGrownUps(view, picked) {
        var picker = ApiClient.getUsers && startPicker(view, '#DefaultKidsModeGrownUps');
        if (!picker) return;
        if (picker.dataset.bound !== 'true') {
            picker.dataset.bound = 'true';
            picker.addEventListener('input', function (e) {
                var row = e.target.classList.contains('kidsGrownUpTitle') && e.target.closest('.kidsGrownUpRow');
                if (row && e.target.value.trim()) row.querySelector('.adminKidsGrownUpCb').checked = true;
            });
        }
        var generation = defaultsState.generation;
        var child = defaultsState.user && defaultsState.user.id;
        ApiClient.getUsers().then(function (users) {
            if (generation !== defaultsState.generation) return;
            users = (users || []).filter(function (u) { return u.Id !== child; });
            if (users.length === 0) {
                picker.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">No other users.</div>';
                return;
            }
            picker.innerHTML = users.map(function (user) {
                var mine = picked.filter(function (g) { return g.userId === user.Id; })[0];
                return '<div class="kidsGrownUpRow" data-id="' + esc(user.Id) + '" data-name="' + esc(user.Name || '') + '" style="display:flex;align-items:center;gap:8px;padding:6px 8px;">' +
                    '<input type="checkbox" class="adminKidsGrownUpCb" aria-label="' + esc(user.Name || 'User') + '"' + (mine ? ' checked' : '') + ' style="accent-color:#00a4dc;width:16px;height:16px;">' +
                    '<div style="flex:1;min-width:0;font-size:0.9em;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">' + esc(user.Name || 'User') + '</div>' +
                    '<input type="text" class="homeCustomListInput kidsGrownUpTitle" list="KidsGrownUpTitles" maxlength="40" placeholder="Title, like Mom" aria-label="Title for ' + esc(user.Name || 'User') + '" value="' + esc(mine ? mine.title : '') + '" style="width:12em;">' +
                    '</div>';
            }).join('');
        });
    }

    function loadAdminLibraryPicker(view, selectedIds) {
        var picker = startPicker(view, '#DefaultLibraryPicker');
        if (!picker) return;
        var generation = defaultsState.generation;
        loadLibraries().then(function (libraries) {
            if (generation !== defaultsState.generation) return;
            var items = withSavedLibraries(libraries.filter(function (item) {
                var ct = item.CollectionType;
                return ct === 'movies' || ct === 'tvshows' || ct === 'mixed';
            }), libraries, selectedIds);
            if (items.length === 0) {
                picker.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">No media libraries found.</div>';
                return;
            }
            var html = '';
            for (var i = 0; i < items.length; i++) {
                var item = items[i];
                var isChecked = selectedIds.indexOf(item.Id) !== -1;
                var typeLabel = { movies: 'Movies', tvshows: 'Shows', mixed: 'Mixed' }[item.CollectionType] || item.CollectionType || '';
                html += '<label style="display:flex;align-items:center;gap:8px;padding:6px 8px;border-radius:4px;cursor:pointer;' + (isChecked ? 'background:rgba(0,164,220,0.1);' : '') + '">' +
                    '<input type="checkbox" class="adminLibraryCb" data-id="' + esc(item.Id) + '"' + (isChecked ? ' checked' : '') + ' style="accent-color:#00a4dc;width:16px;height:16px;">' +
                    '<div style="flex:1;min-width:0;"><div style="font-size:0.9em;color:rgba(128,128,128,0.9);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">' + esc(item.Name || 'Untitled') + '</div>' +
                    '<div style="font-size:0.75em;color:rgba(128,128,128,0.4);">' + esc(typeLabel) + '</div></div></label>';
            }
            picker.innerHTML = html;
        }).catch(function () {
            if (generation === defaultsState.generation) showLibrariesFailed(picker);
        });
    }

    function loadAdminGenrePicker(view, selectedIds) {
        var picker = startPicker(view, '#DefaultGenrePicker');
        if (!picker) return;
        var generation = defaultsState.generation;
        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        fetch(serverUrl + '/Moonfin/Genres', { method: 'GET', headers: moonfinAuthHeaders() })
            .then(function (r) { return r.json(); })
            .then(function (data) {
                if (generation !== defaultsState.generation) return;
                var genres = data.Items || data.items || [];
                if (genres.length === 0) {
                    picker.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">No genres found.</div>';
                    return;
                }
                var html = '';
                for (var i = 0; i < genres.length; i++) {
                    var g = genres[i];
                    var gId = g.id || g.Id;
                    var gName = g.name || g.Name;
                    // The apps match excluded genres by name. Older saves hold ids, so those still tick.
                    var isChecked = selectedIds.indexOf(gName) !== -1 || selectedIds.indexOf(gId) !== -1;
                    html += '<label style="display:flex;align-items:center;gap:8px;padding:6px 8px;border-radius:4px;cursor:pointer;' + (isChecked ? 'background:rgba(0,164,220,0.1);' : '') + '">' +
                        '<input type="checkbox" class="adminGenreCb" data-id="' + esc(gName) + '"' + (isChecked ? ' checked' : '') + ' style="accent-color:#00a4dc;width:16px;height:16px;">' +
                        '<div style="flex:1;min-width:0;"><div style="font-size:0.9em;color:rgba(128,128,128,0.9);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">' + esc(gName) + '</div></div></label>';
                }
                picker.innerHTML = html;
            })
            .catch(function () {
                picker.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">Failed to load genres.</div>';
            });
    }

    function renderScreensaverPickerRows(picker, cbClass, entries, selectedValues) {
        var html = '';
        for (var i = 0; i < entries.length; i++) {
            var entry = entries[i];
            var isChecked = selectedValues.indexOf(entry.value) !== -1;
            html += '<label style="display:flex;align-items:center;gap:8px;padding:6px 8px;border-radius:4px;cursor:pointer;' + (isChecked ? 'background:rgba(0,164,220,0.1);' : '') + '">' +
                '<input type="checkbox" class="' + cbClass + '" data-value="' + esc(entry.value) + '"' + (isChecked ? ' checked' : '') + ' style="accent-color:#00a4dc;width:16px;height:16px;">' +
                '<div style="flex:1;min-width:0;"><div style="font-size:0.9em;color:rgba(128,128,128,0.9);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">' + esc(entry.label) + '</div></div></label>';
        }
        picker.innerHTML = html;
    }

    function loadMediaLibraryPicker(view, pickerSelector, checkboxClass, selectedIds) {
        var picker = startPicker(view, pickerSelector);
        if (!picker) return;
        var generation = defaultsState.generation;
        loadLibraries().then(function (libraries) {
            if (generation !== defaultsState.generation) return;
            var items = withSavedLibraries(libraries.filter(function (item) {
                var ct = item.CollectionType;
                return ct === 'movies' || ct === 'tvshows' || ct === 'mixed' || !ct;
            }), libraries, selectedIds);
            if (items.length === 0) {
                picker.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">No media libraries found.</div>';
                return;
            }
            renderScreensaverPickerRows(picker, checkboxClass, items.map(function (item) {
                return { value: item.Id, label: item.Name || 'Untitled' };
            }), selectedIds);
        }).catch(function () {
            if (generation === defaultsState.generation) showLibrariesFailed(picker);
        });
    }

    function loadScreensaverCollectionPicker(view, selectedIds) {
        var picker = startPicker(view, '#DefaultScreensaverCollectionPicker');
        if (!picker) return;
        var generation = defaultsState.generation;
        var userId = ApiClient.getCurrentUserId();
        ApiClient.getItems(userId, {
            userId: userId,
            includeItemTypes: 'BoxSet',
            sortBy: 'SortName',
            sortOrder: 'Ascending',
            recursive: true,
            limit: 100
        }).then(function (result) {
            if (generation !== defaultsState.generation) return;
            var items = result.Items || [];
            if (items.length === 0) {
                picker.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">No collections found.</div>';
                return;
            }
            renderScreensaverPickerRows(picker, 'screensaverCollectionCb', items.map(function (item) {
                return { value: item.Id, label: item.Name || 'Untitled' };
            }), selectedIds);
        });
    }

    function loadScreensaverGenrePicker(view, selectedNames) {
        var picker = startPicker(view, '#DefaultScreensaverGenrePicker');
        if (!picker) return;
        var generation = defaultsState.generation;
        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        fetch(serverUrl + '/Moonfin/Genres', { method: 'GET', headers: moonfinAuthHeaders() })
            .then(function (r) { return r.json(); })
            .then(function (data) {
                if (generation !== defaultsState.generation) return;
                var genres = data.Items || data.items || [];
                if (genres.length === 0) {
                    picker.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">No genres found.</div>';
                    return;
                }
                // Clients store screensaver genre exclusions by name, not id
                renderScreensaverPickerRows(picker, 'screensaverGenreCb', genres.map(function (g) {
                    var gName = g.name || g.Name || '';
                    return { value: gName, label: gName };
                }), selectedNames);
            })
            .catch(function () {
                picker.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.5);font-size:0.9em;">Failed to load genres.</div>';
            });
    }

    var DRAG_GRIP = '<span class="moonfinGrip" title="Drag to move" aria-hidden="true"><svg viewBox="0 0 10 16" width="10" height="16" fill="currentColor">'
        + [2, 8].map(function (x) {
            return [3, 8, 13].map(function (y) { return '<circle cx="' + x + '" cy="' + y + '" r="1.5"/>'; }).join('');
        }).join('') + '</svg></span>';
    var ROW_ARROWS = '<button type="button" class="homeLayoutIconButton" data-dir="up" title="Move up" aria-label="Move up">&#x2191;</button>'
        + '<button type="button" class="homeLayoutIconButton" data-dir="down" title="Move down" aria-label="Move down">&#x2193;</button>';

    // Scrolls whatever holds the list while a row is dragged near its top or bottom edge.
    function scrollNearEdge(list, y) {
        for (var box = list; box; box = box.parentElement) {
            var isPage = box === document.scrollingElement;
            if (box.scrollHeight <= box.clientHeight || !(isPage || /auto|scroll/.test(getComputedStyle(box).overflowY))) continue;
            var rect = box.getBoundingClientRect();
            var top = isPage ? 0 : Math.max(rect.top, 0);
            var bottom = isPage ? window.innerHeight : Math.min(rect.bottom, window.innerHeight);
            var edge = Math.min(80, (bottom - top) / 4);
            var past = y < top + edge ? y - top - edge : y > bottom - edge ? y - bottom + edge : 0;
            var before = box.scrollTop;
            box.scrollTop += Math.max(-16, Math.min(16, past / 4));
            if (box.scrollTop !== before) return;
        }
    }

    // Lets a list's .moonfinOrderRow rows be dragged by their grip or moved with their arrows.
    // onMove gets the row's old and new place, for lists that draw themselves from an array.
    function bindRowOrder(list, onMove) {
        if (list.dataset.orderBound) return;
        list.dataset.orderBound = 'true';

        function rows() {
            return Array.prototype.slice.call(list.querySelectorAll('.moonfinOrderRow'));
        }

        function moved(from, to) {
            if (onMove) onMove(from, to);
            list.dispatchEvent(new Event('change', { bubbles: true }));
        }

        list.addEventListener('click', function (e) {
            var button = e.target.closest('[data-dir]');
            if (!button) return;
            var all = rows();
            var row = button.closest('.moonfinOrderRow');
            var from = all.indexOf(row);
            var to = button.dataset.dir === 'up' ? from - 1 : from + 1;
            if (!all[to]) return;
            list.insertBefore(row, to < from ? all[to] : all[to].nextSibling);
            moved(from, to);
            rows()[to].querySelector('[data-dir="' + button.dataset.dir + '"]').focus();
        });

        list.addEventListener('pointerdown', function (e) {
            var grip = e.target.closest('.moonfinGrip');
            if (!grip || e.button || list.querySelector('.is-dragging')) return;
            e.preventDefault();
            var row = grip.closest('.moonfinOrderRow');
            var from = rows().indexOf(row);
            var after = row.nextSibling;
            var y = e.clientY;
            var grabbedAt = y - row.getBoundingClientRect().top;
            var canceled = false;
            var frame;

            // The other rows move around the dragged one, which has to stay in the page to keep the pointer.
            function follow() {
                if (!row.isConnected) return;
                frame = requestAnimationFrame(follow);
                scrollNearEdge(list, y);
                row.style.transform = '';
                var all = rows();
                var at = all.indexOf(row);
                function middle(other) {
                    var rect = other.getBoundingClientRect();
                    return rect.top + rect.height / 2;
                }
                for (var up = at - 1; up >= 0 && y < middle(all[up]); up--) list.insertBefore(all[up], row.nextSibling);
                for (var down = at + 1; down < all.length && y > middle(all[down]); down++) list.insertBefore(all[down], row);
                all = rows();
                var slot = row.getBoundingClientRect();
                var highest = all[0].getBoundingClientRect().top - slot.top;
                var lowest = all[all.length - 1].getBoundingClientRect().bottom - slot.bottom;
                row.style.transform = 'translateY(' + Math.max(highest, Math.min(lowest, y - grabbedAt - slot.top)) + 'px)';
            }

            grip.setPointerCapture(e.pointerId);
            grip.onpointermove = function (move) { y = move.clientY; };
            grip.onpointercancel = function () { canceled = true; };
            grip.onlostpointercapture = function () {
                cancelAnimationFrame(frame);
                row.classList.remove('is-dragging');
                row.style.transform = '';
                if (canceled) list.insertBefore(row, after);
                var to = rows().indexOf(row);
                if (to !== from) moved(from, to);
            };
            row.classList.add('is-dragging');
            follow();
        });
    }

    // Adds a row with a checkbox to a list of choices. One that can't be hidden gets a check mark instead.
    function addChoiceRow(list, className, item, fixedOrder) {
        var row = document.createElement('div');
        row.className = className + (fixedOrder ? '' : ' moonfinOrderRow');
        row.dataset.id = item.id;
        row.style.cssText = 'display:flex;align-items:center;gap:8px;padding:5px 8px;border-radius:4px;margin-bottom:2px;background:rgba(128,128,128,0.03);';
        row.innerHTML = (fixedOrder ? '' : DRAG_GRIP)
            + (item.hideable === false
                ? '<span title="Always shown" style="width:16px;height:16px;flex-shrink:0;text-align:center;color:rgba(128,128,128,0.35);">&#x2713;</span>'
                : '<input type="checkbox"' + (item.checked ? ' checked' : '') + ' style="accent-color:#00a4dc;width:16px;height:16px;flex-shrink:0;">')
            + '<span style="flex:1;font-size:0.9em;color:rgba(128,128,128,0.9);">' + esc(item.label) + '</span>'
            + (fixedOrder ? '' : ROW_ARROWS);
        list.appendChild(row);
    }

    function loadRatingSourcesPicker(view, selectedIds, listSelector) {
        var container = view.querySelector(listSelector || '#DefaultMdblistRatingSourcesList');
        if (!container) return;
        var selectedSet = {};
        var ordered = [];
        if (selectedIds && selectedIds.length > 0) {
            selectedIds.forEach(function (id) {
                if (id === 'rtAudience') id = 'tomatoes_audience';
                var src = RATING_SOURCES.find(function (s) { return s.id === id; });
                if (src) { ordered.push({ id: src.id, label: src.label, checked: true }); selectedSet[id] = true; }
            });
        }
        RATING_SOURCES.forEach(function (src) {
            if (!selectedSet[src.id]) ordered.push({ id: src.id, label: src.label, checked: false });
        });
        container.innerHTML = '';
        ordered.forEach(function (item) { addChoiceRow(container, 'mdblistRatingItem', item); });
        bindRowOrder(container);
    }

    function getRatingSourcesValue(view, listSelector) {
        var items = view.querySelectorAll((listSelector || '#DefaultMdblistRatingSourcesList') + ' .mdblistRatingItem');
        var result = [];
        items.forEach(function (item) {
            var cb = item.querySelector('input[type=checkbox]');
            if (cb && cb.checked) result.push(item.dataset.id);
        });
        return result.length > 0 ? result : null;
    }

    // ISO 639-2 codes, matching the table Core resolves track languages against.
    // The audio and subtitle pickers share the list so the two stay in sync.
    var LANGUAGE_OPTIONS = [
        ['auto', 'Server Default'],
        ['ara', 'Arabic'], ['dan', 'Danish'], ['deu', 'German'], ['eng', 'English'],
        ['fin', 'Finnish'], ['fra', 'French'], ['hin', 'Hindi'], ['ita', 'Italian'],
        ['jpn', 'Japanese'], ['kor', 'Korean'], ['nld', 'Dutch'], ['nor', 'Norwegian'],
        ['pol', 'Polish'], ['por', 'Portuguese'], ['rus', 'Russian'], ['spa', 'Spanish'],
        ['swe', 'Swedish'], ['tha', 'Thai'], ['tur', 'Turkish'], ['zho', 'Chinese'],
        ['afr', 'Afrikaans'], ['aka', 'Akan'], ['amh', 'Amharic'], ['asm', 'Assamese'],
        ['aze', 'Azerbaijani'], ['bak', 'Bashkir'], ['bel', 'Belarusian'], ['bem', 'Bemba'],
        ['ben', 'Bengali'], ['bod', 'Tibetan'], ['bos', 'Bosnian'], ['bre', 'Breton'],
        ['bul', 'Bulgarian'], ['cat', 'Catalan'], ['ces', 'Czech'], ['cha', 'Chamorro'],
        ['che', 'Chechen'], ['chv', 'Chuvash'], ['cos', 'Corsican'], ['cre', 'Cree'],
        ['crh', 'Crimean Tatar'], ['cym', 'Welsh'], ['div', 'Divehi'], ['dzo', 'Dzongkha'],
        ['ell', 'Greek'], ['est', 'Estonian'], ['eus', 'Basque'], ['ewe', 'Ewe'],
        ['fao', 'Faroese'], ['fas', 'Persian'], ['fij', 'Fijian'], ['fil', 'Filipino'],
        ['frc', 'French (Canada)'], ['ful', 'Fulah'], ['gla', 'Scottish Gaelic'], ['gle', 'Irish'],
        ['glg', 'Galician'], ['grn', 'Guarani'], ['guj', 'Gujarati'], ['hat', 'Haitian Creole'],
        ['hau', 'Hausa'], ['haw', 'Hawaiian'], ['heb', 'Hebrew'], ['hil', 'Hiligaynon'],
        ['hmn', 'Hmong'], ['hrv', 'Croatian'], ['hun', 'Hungarian'], ['hye', 'Armenian'],
        ['ibo', 'Igbo'], ['iii', 'Sichuan Yi'], ['iku', 'Inuktitut'], ['ind', 'Indonesian'],
        ['isl', 'Icelandic'], ['jav', 'Javanese'], ['kal', 'Kalaallisut'], ['kan', 'Kannada'],
        ['kas', 'Kashmiri'], ['kat', 'Georgian'], ['kau', 'Kanuri'], ['kaz', 'Kazakh'],
        ['khm', 'Khmer'], ['kik', 'Kikuyu'], ['kin', 'Kinyarwanda'], ['kir', 'Kyrgyz'],
        ['kok', 'Konkani'], ['kom', 'Komi'], ['kon', 'Kongo'], ['kua', 'Kuanyama'],
        ['kur', 'Kurdish'], ['lao', 'Lao'], ['lat', 'Latin'], ['lav', 'Latvian'],
        ['lim', 'Limburgish'], ['lin', 'Lingala'], ['lit', 'Lithuanian'], ['ltz', 'Luxembourgish'],
        ['lug', 'Ganda'], ['luo', 'Luo'], ['mal', 'Malayalam'], ['mar', 'Marathi'],
        ['mkd', 'Macedonian'], ['mlg', 'Malagasy'], ['mlt', 'Maltese'], ['mon', 'Mongolian'],
        ['mri', 'Maori'], ['msa', 'Malay'], ['mya', 'Burmese'], ['nav', 'Navajo'],
        ['nbl', 'South Ndebele'], ['nde', 'North Ndebele'], ['ndo', 'Ndonga'], ['nds', 'Low German'],
        ['nep', 'Nepali'], ['new', 'Newari'], ['nno', 'Norwegian Nynorsk'], ['nob', 'Norwegian Bokmål'],
        ['nya', 'Chichewa'], ['oci', 'Occitan'], ['oji', 'Ojibwa'], ['ori', 'Oriya'],
        ['orm', 'Oromo'], ['oss', 'Ossetian'], ['pan', 'Punjabi'], ['pus', 'Pashto'],
        ['que', 'Quechua'], ['roh', 'Romansh'], ['ron', 'Romanian'], ['run', 'Rundi'],
        ['san', 'Sanskrit'], ['sin', 'Sinhala'], ['slk', 'Slovak'], ['slv', 'Slovenian'],
        ['sme', 'Northern Sami'], ['sna', 'Shona'], ['snd', 'Sindhi'], ['som', 'Somali'],
        ['sot', 'Southern Sotho'], ['sqi', 'Albanian'], ['srd', 'Sardinian'], ['srp', 'Serbian'],
        ['ssw', 'Swati'], ['sun', 'Sundanese'], ['swa', 'Swahili'], ['syr', 'Syriac'],
        ['tam', 'Tamil'], ['tat', 'Tatar'], ['tel', 'Telugu'], ['tgk', 'Tajik'],
        ['tgl', 'Tagalog'], ['tir', 'Tigrinya'], ['tsn', 'Tswana'], ['tso', 'Tsonga'],
        ['tuk', 'Turkmen'], ['uig', 'Uyghur'], ['ukr', 'Ukrainian'], ['urd', 'Urdu'],
        ['uzb', 'Uzbek'], ['vie', 'Vietnamese'], ['wol', 'Wolof'], ['xho', 'Xhosa'],
        ['yid', 'Yiddish'], ['yor', 'Yoruba'], ['zha', 'Zhuang'], ['zul', 'Zulu']
    ];

    // Fallback pickers leave auto out because an empty value already means no fallback.
    function fillLanguageSelect(view, selector, excludeAuto, includeOriginal) {
        var select = view.querySelector(selector);
        if (!select || select.dataset.filled) return;
        select.dataset.filled = 'true';
        var html = '<option value="">Not set (user decides)</option>';
        for (var i = 0; i < LANGUAGE_OPTIONS.length; i++) {
            var code = LANGUAGE_OPTIONS[i][0];
            if (code === 'auto' && excludeAuto) continue;
            var label = LANGUAGE_OPTIONS[i][1];
            html += '<option value="' + esc(code) + '">'
                + esc(code === 'auto' ? label : label + ' (' + code + ')') + '</option>';
            if (code === 'auto' && includeOriginal) {
                html += '<option value="originallanguage">Original Language</option>';
            }
        }
        select.innerHTML = html;
    }

    // Same ids and declaration order as DetailButton in Core, so an untouched
    // arrangement here matches what a fresh client shows.
    var DETAIL_BUTTONS = [
        { id: 'seerrRequest', label: 'Request' },
        { id: 'seerrRequest4k', label: 'Request 4K' },
        { id: 'shuffle', label: 'Shuffle' },
        { id: 'restart', label: 'Restart', canHide: false },
        { id: 'audio', label: 'Audio' },
        { id: 'subtitles', label: 'Subtitles' },
        { id: 'version', label: 'Version' },
        { id: 'cast', label: 'Cast' },
        { id: 'trailer', label: 'Trailer' },
        { id: 'watchWithGroup', label: 'Watch with group' },
        { id: 'watched', label: 'Watched' },
        { id: 'favorite', label: 'Favorite' },
        { id: 'personalRating', label: 'Rate' },
        { id: 'playlist', label: 'Playlist' },
        { id: 'download', label: 'Download' },
        { id: 'deleteFiles', label: 'Delete files' },
        { id: 'goToSeries', label: 'Go to series' },
        { id: 'seerrWatchlist', label: 'Watchlist' },
        { id: 'seerrReportIssue', label: 'Report Issue' },
        { id: 'seerrManage', label: 'Manage Requests' },
        { id: 'admin', label: 'Admin' }
    ];

    var OSD_BUTTONS = [
        { id: 'syncPlay', label: 'SyncPlay' },
        { id: 'favorite', label: 'Favorite' },
        { id: 'speed', label: 'Playback Speed' },
        { id: 'chapters', label: 'Chapters' },
        { id: 'subtitles', label: 'Subtitles' },
        { id: 'audio', label: 'Audio' },
        { id: 'castAndCrew', label: 'Cast & Crew' },
        { id: 'cast', label: 'Cast' },
        { id: 'volume', label: 'Volume' },
        { id: 'quality', label: 'Quality' },
        { id: 'zoom', label: 'Zoom' },
        { id: 'orientation', label: 'Orientation' },
        { id: 'info', label: 'Info' },
        { id: 'fullscreen', label: 'Fullscreen' },
        { id: 'floatOnTop', label: 'Float on Top' }
    ];

    var DETAIL_METADATA = [
        { id: 'year', label: 'Release Year' },
        { id: 'parentalRating', label: 'Parental Rating' },
        { id: 'runtimeAndSeasons', label: 'Runtime & Seasons' },
        { id: 'status', label: 'Series Status' },
        { id: 'upcomingEpisodeDate', label: 'Upcoming Episodes' },
        { id: 'genres', label: 'Genres' },
        { id: 'seerrAvailability', label: 'Seerr Availability' }
    ];

    // The app's Details screen section ids, which are what the hidden lists store.
    var DETAIL_SECTIONS = [
        { id: 'logo', label: 'Logo' },
        { id: 'tagline', label: 'Tagline' },
        { id: 'poster', label: 'Poster' },
        { id: 'versionBadge', label: 'Version badge' },
        { id: 'upNext', label: 'Next Up' },
        { id: 'lyrics', label: 'Lyrics' },
        { id: 'cast', label: 'Cast' },
        { id: 'crew', label: 'Directors & writers' },
        { id: 'studios', label: 'Studios' },
        { id: 'chapters', label: 'Chapters' },
        { id: 'extras', label: 'Extras' },
        { id: 'collections', label: 'Collections' },
        { id: 'moreLikeThis', label: 'More Like This' },
        { id: 'reviews', label: 'Reviews' },
        { id: 'moreEpisodes', label: 'More episodes' },
        { id: 'mediaInfo', label: 'Media info' },
        { id: 'seerrGenresTags', label: 'Seerr: Genres & tags' },
        { id: 'seerrStats', label: 'Seerr: Stats' },
        { id: 'seerrStreaming', label: 'Seerr: Streaming services' },
        { id: 'seerrRecommendations', label: 'Seerr: Recommendations' },
        { id: 'seerrSimilar', label: 'Seerr: Similar titles' },
        { id: 'seerrCollection', label: 'Seerr: Collection banner' },
        { id: 'seerrPersonAppearances', label: 'Seerr: Appearances' },
        { id: 'seerrPersonCrew', label: 'Seerr: Crew credits' },
        { id: 'biography', label: 'Person pages: Biography' },
        { id: 'birthplace', label: 'Person pages: Birthplace' },
        { id: 'personLinks', label: 'Person pages: Links (phones and desktops only)' },
        { id: 'guestAppearances', label: 'Person pages: Guest appearances' },
        { id: 'musicVideos', label: 'Person pages: Music videos' },
        { id: 'playlistOrder', label: 'Collection pages: Playlist order' },
        { id: 'bookGenres', label: 'Book genres' },
        { id: 'photoExif', label: 'Photo details' }
    ];

    function loadButtonPicker(view, selector, buttons, order, hidden, fixedOrder) {
        var container = view.querySelector(selector);
        if (!container) return;
        var hiddenSet = {};
        if (hidden && Array.isArray(hidden)) {
            hidden.forEach(function (id) { hiddenSet[id] = true; });
        }

        var ordered = [];
        var addedSet = {};

        function entryFor(btn) {
            var hideable = btn.canHide !== false;
            return {
                id: btn.id,
                label: btn.label,
                hideable: hideable,
                checked: hideable ? !hiddenSet[btn.id] : true
            };
        }

        if (order && Array.isArray(order) && order.length > 0) {
            order.forEach(function (id) {
                var btn = buttons.find(function (b) { return b.id === id; });
                if (btn) {
                    ordered.push(entryFor(btn));
                    addedSet[btn.id] = true;
                }
            });
        }

        buttons.forEach(function (btn) {
            if (!addedSet[btn.id]) {
                ordered.push(entryFor(btn));
            }
        });

        var isConfigured = !!((order && order.length) || (hidden && hidden.length));

        container.innerHTML = '';
        container.dataset.edited = 'false';

        var bar = document.createElement('div');
        bar.className = 'detailButtonPickerBar';
        bar.style.cssText = 'display:flex;align-items:center;gap:8px;margin-bottom:6px;';
        bar.innerHTML =
            '<span class="detailButtonPickerState fieldDescription" style="flex:1;margin:0;"></span>' +
            '<button type="button" class="detailButtonClearBtn" style="background:none;border:1px solid rgba(128,128,128,0.2);border-radius:3px;color:rgba(128,128,128,0.7);padding:2px 8px;cursor:pointer;font-size:0.85em;">Clear</button>';
        container.appendChild(bar);

        ordered.forEach(function (item) { addChoiceRow(container, 'detailButtonItem', item, fixedOrder); });

        setButtonPickerConfigured(container, isConfigured);

        if (!container.dataset.hasListener) {
            container.dataset.hasListener = 'true';
            container.addEventListener('click', function (e) {
                if (!e.target.closest('.detailButtonClearBtn')) return;
                // Back to not set, so the push stops carrying a layout at all.
                loadButtonPicker(view, selector, buttons, null, null, fixedOrder);
                container.dataset.edited = 'true';
            });

            bindRowOrder(container);
            container.addEventListener('change', function () {
                setButtonPickerConfigured(container, true);
                container.dataset.edited = 'true';
            });
        }
    }

    function setButtonPickerConfigured(container, configured) {
        container.dataset.configured = configured ? 'true' : 'false';
        var state = container.querySelector('.detailButtonPickerState');
        var clear = container.querySelector('.detailButtonClearBtn');
        if (state) {
            state.textContent = configured
                ? 'Set by you. Applying defaults will replace each user\'s button layout.'
                : 'Not set. Users keep their own button layout.';
        }
        if (clear) {
            clear.style.display = configured ? '' : 'none';
        }
    }

    // One picker stands in for the Tv, Mobile and Desktop keys, and shows whichever is set
    // first. Until the admin changes it, each key keeps the value it has, so differing
    // layouts aren't flattened into one.
    function collectFormFactorPicker(view, d, selector, orderKey, hiddenKey) {
        var container = view.querySelector(selector);
        if (!container || container.dataset.edited !== 'true') return;
        var value = getButtonPickerValue(view, selector);
        ['Tv', 'Mobile', 'Desktop'].forEach(function (formFactor) {
            if (orderKey) d[orderKey + formFactor] = value.order;
            d[hiddenKey + formFactor] = value.hidden;
        });
    }

    function getButtonPickerValue(view, selector) {
        var container = view.querySelector(selector);

        // An untouched picker sends nothing. It renders every button either way, so its
        // contents would read as a choice and overwrite what each user arranged.
        if (!container || container.dataset.configured !== 'true') {
            return { order: null, hidden: null };
        }

        var items = container.querySelectorAll('.detailButtonItem');
        var order = [];
        var hidden = [];
        items.forEach(function (item) {
            var cb = item.querySelector('input[type=checkbox]');
            var id = item.dataset.id;
            order.push(id);
            if (cb && !cb.checked) {
                hidden.push(id);
            }
        });
        return {
            order: order.length > 0 ? order : null,
            hidden: hidden.length > 0 ? hidden : null
        };
    }


    // Same order and wording as LibrarySortBy in Core. The two flagged
    // sorts run through their own endpoint, so only the rows that read
    // that endpoint offer them.
    var LIBRARY_SORT_OPTIONS = [
        ['playlistOrder', 'Playlist Order', true],
        ['name', 'Name'],
        ['dateAdded', 'Date Added'],
        ['dateEpisodeAdded', 'Date Episode Added'],
        ['premiereDate', 'Release Date'],
        ['rating', 'Rating'],
        ['runtime', 'Runtime'],
        ['random', 'Random'],
        ['criticRating', 'Critic Rating'],
        ['communityRating', 'Community Rating'],
        ['myRating', 'My Rating', true],
        ['datePlayed', 'Last Played'],
        ['playCount', 'Play Count'],
        ['albumArtist', 'Album Artist'],
        ['album', 'Album'],
        ['artist', 'Artist'],
        ['trackNumber', 'Number'],
        ['genre', 'Genre'],
        ['foldersFirst', 'Folders First']
    ];

    function fillSelect(view, selector, options) {
        var select = view.querySelector(selector);
        if (!select || select.dataset.filled) return;
        select.dataset.filled = 'true';
        select.innerHTML = '<option value="">Not set (user decides)</option>' + options.map(function(option) {
            return '<option value="' + esc(option[0]) + '">' + esc(option[1]) + '</option>';
        }).join('');
    }

    function fillSortSelect(view, selector, includeDedicated) {
        fillSelect(view, selector, LIBRARY_SORT_OPTIONS.filter(function(option) {
            return includeDedicated || !option[2];
        }));
    }

    var EXTERNAL_ROW_SORT_OPTIONS = [
        ['none', 'Default (List Order)'],
        ['name', 'Name'],
        ['releaseDate', 'Release Date'],
        ['rating', 'Rating'],
        ['popularity', 'Popularity'],
        ['shuffle', 'Shuffle']
    ];

    var SEGMENT_ACTIONS = [
        ['doNothing', 'Do nothing'],
        ['skip', 'Skip automatically'],
        ['askToSkip', 'Ask before skipping']
    ];

    var SEGMENT_TYPES = ['intro', 'recap', 'preview', 'commercial', 'outro'];

    function segmentActionSelector(type) {
        return '#DefaultSegmentAction' + type.charAt(0).toUpperCase() + type.slice(1);
    }

    function loadSegmentActions(view, raw) {
        var stored = {};
        String(raw || '').split(',').forEach(function(part) {
            var pair = part.split(':');
            if (pair.length !== 2) return;
            var name = pair[0].trim().toLowerCase();
            if (name) stored[name] = pair[1].trim();
        });
        SEGMENT_TYPES.forEach(function (type) {
            fillSelect(view, segmentActionSelector(type), SEGMENT_ACTIONS);
            var el = view.querySelector(segmentActionSelector(type));
            if (!el) return;
            el.value = stored[type] || '';
        });
    }

    // Written in the order the clients write it, so a value that came
    // from a client and goes back untouched is unchanged.
    function getSegmentActionsValue(view) {
        var parts = [];
        SEGMENT_TYPES.forEach(function(type) {
            var el = view.querySelector(segmentActionSelector(type));
            if (el && el.value) parts.push(type + ':' + el.value);
        });
        return parts.length > 0 ? parts.join(',') : null;
    }

    var HOME_ROW_IMAGE_TYPE_OPTIONS = '<option value="">Not set (user decides)</option>'
        + '<option value="poster">Poster</option>'
        + '<option value="thumb">Thumbnail</option>'
        + '<option value="banner">Banner</option>';

    // Continue Watching has its own setting above, and Library Buttons has no artwork to pick.
    var HOME_ROW_IMAGE_TYPE_SKIPPED = { resume: true, librarybuttons: true, mdblist_watching_now: true };

    function loadHomeRowImageTypes(view, raw) {
        var stored = {};
        String(raw || '').split(',').forEach(function (part) {
            var pair = part.split(':');
            if (pair.length !== 2) return;
            var name = pair[0].trim().toLowerCase();
            if (name) stored[name] = pair[1].trim().toLowerCase();
        });
        var container = view.querySelector('#DefaultHomeRowImageTypes');
        if (!container) return;
        if (!container.dataset.filled) {
            container.dataset.filled = 'true';
            var html = '';
            HOME_SECTION_DEFINITIONS.forEach(function (row) {
                if (HOME_ROW_IMAGE_TYPE_SKIPPED[row.type]) return;
                var id = 'DefaultHomeRowImageType_' + row.type;
                html += '<div class="inputContainer">'
                    + '<label class="inputLabel inputLabelUnfocused" for="' + esc(id) + '">' + esc(row.label) + '</label>'
                    + '<select id="' + esc(id) + '" is="emby-select" data-row="' + esc(row.type) + '">' + HOME_ROW_IMAGE_TYPE_OPTIONS + '</select>'
                    + '</div>';
            });
            container.innerHTML = html;
        }
        container.querySelectorAll('select[data-row]').forEach(function (el) {
            el.value = stored[el.dataset.row] || '';
        });
    }

    function getHomeRowImageTypesValue(view) {
        var parts = [];
        view.querySelectorAll('#DefaultHomeRowImageTypes select[data-row]').forEach(function (el) {
            if (el.value) parts.push(el.dataset.row + ':' + el.value);
        });
        return parts.length > 0 ? parts.join(',') : null;
    }

    var SEERR_DISCOVERY_ROWS = [
        { id: 'shortcuts', label: 'Seerr Browse' },
        { id: 'recent_requests', label: 'Recent Requests' },
        { id: 'watchlist', label: 'Your Watchlist' },
        { id: 'recently_added', label: 'Recently Added' },
        { id: 'trending', label: 'Trending' },
        { id: 'popular_movies', label: 'Popular Movies' },
        { id: 'movie_genres', label: 'Movie Genres' },
        { id: 'upcoming_movies', label: 'Upcoming Movies' },
        { id: 'studios', label: 'Studios' },
        { id: 'popular_series', label: 'Popular Series' },
        { id: 'series_genres', label: 'Series Genres' },
        { id: 'upcoming_series', label: 'Upcoming Series' },
        { id: 'networks', label: 'Networks' }
    ];

    function loadSeerrDiscoveryPicker(view, order, hidden) {
        var container = view.querySelector('#DefaultSeerrDiscoveryList');
        if (!container) return;
        var hiddenSet = {};
        if (hidden && Array.isArray(hidden)) {
            hidden.forEach(function (id) { hiddenSet[id] = true; });
        }

        var ordered = [];
        var addedSet = {};

        if (order && Array.isArray(order) && order.length > 0) {
            order.forEach(function (id) {
                var row = SEERR_DISCOVERY_ROWS.find(function (r) { return r.id === id; });
                if (row) {
                    ordered.push({ id: row.id, label: row.label, checked: !hiddenSet[row.id] });
                    addedSet[row.id] = true;
                }
            });
        }

        SEERR_DISCOVERY_ROWS.forEach(function (row) {
            if (!addedSet[row.id]) {
                ordered.push({ id: row.id, label: row.label, checked: !hiddenSet[row.id] });
            }
        });

        container.innerHTML = '';
        ordered.forEach(function (item) { addChoiceRow(container, 'seerrDiscoveryItem', item); });

        bindRowOrder(container);
    }

    // Clients carry Seerr rows as seerrRows.rowOrder, which lists the visible rows in
    // order and treats every row it leaves out as switched off.
    function getSeerrDiscoveryRowOrder(view) {
        var items = view.querySelectorAll('#DefaultSeerrDiscoveryList .seerrDiscoveryItem');
        var rowOrder = [];
        items.forEach(function (item) {
            var cb = item.querySelector('input[type=checkbox]');
            if (!cb || cb.checked) {
                rowOrder.push(item.dataset.id);
            }
        });
        return rowOrder.length > 0 ? rowOrder : null;
    }

    // Turns a stored rowOrder back into the picker's order plus hidden pair.
    function seerrRowsToPicker(seerrRows) {
        var rowOrder = seerrRows && Array.isArray(seerrRows.rowOrder) ? seerrRows.rowOrder : null;
        if (!rowOrder || rowOrder.length === 0) return { order: null, hidden: null };
        var visible = {};
        rowOrder.forEach(function (id) { visible[id] = true; });
        var hidden = SEERR_DISCOVERY_ROWS
            .filter(function (row) { return !visible[row.id]; })
            .map(function (row) { return row.id; });
        return { order: rowOrder, hidden: hidden.length > 0 ? hidden : null };
    }

    // ── Home layout builder ─────────────────────────────────────────────────

    var HOME_SECTION_DEFINITIONS = [
        { type: 'smalllibrarytiles', label: 'My Media' },
        { type: 'resume', label: 'Continue Watching' },
        { type: 'nextup', label: 'Next Up' },
        { type: 'latestmedia', label: 'Recently Added Media' },
        { type: 'recentlyreleased', label: 'Recently Released' },
        { type: 'livetv', label: 'Live TV' },
        { type: 'onnow', label: 'On Now' },
        { type: 'librarybuttons', label: 'Library Buttons' },
        { type: 'resumeaudio', label: 'Resume Audio' },
        { type: 'resumebook', label: 'Resume Books' },
        { type: 'activerecordings', label: 'Active Recordings' },
        { type: 'collections', label: 'Collections' },
        { type: 'favoritemovies', label: 'Favorite Movies' },
        { type: 'favoriteseries', label: 'Favorite Series' },
        { type: 'favoriteepisodes', label: 'Favorite Episodes' },
        { type: 'favoritepeople', label: 'Favorite People' },
        { type: 'favoriteartists', label: 'Favorite Artists' },
        { type: 'favoritemusicvideos', label: 'Favorite Music Videos' },
        { type: 'favoritealbums', label: 'Favorite Albums' },
        { type: 'favoritesongs', label: 'Favorite Songs' },
        { type: 'genres', label: 'Genres' },
        { type: 'studios', label: 'Studios' },
        { type: 'playlists', label: 'Playlists' },
        { type: 'audioartists', label: 'Artists' },
        { type: 'audioalbums', label: 'Albums' },
        { type: 'audioplaylists', label: 'Audio Playlists' },
        { type: 'sinceyouwatched1', label: 'Since You Watched 1' },
        { type: 'sinceyouwatched2', label: 'Since You Watched 2' },
        { type: 'sinceyouwatched3', label: 'Since You Watched 3' },
        { type: 'sinceyouwatched4', label: 'Since You Watched 4' },
        { type: 'sinceyouwatched5', label: 'Since You Watched 5' },
        { type: 'rewatch', label: 'Rewatch' },
        { type: 'seasonal', label: 'Seasonal' },
        { type: 'seerr_shortcuts', label: 'Seerr Browse' },
        { type: 'seerr_recent_requests', label: 'Seerr Recent Requests' },
        { type: 'seerr_recently_added', label: 'Seerr Recently Added' },
        { type: 'seerr_popular_movies', label: 'Seerr Popular Movies' },
        { type: 'seerr_upcoming_movies', label: 'Seerr Upcoming Movies' },
        { type: 'seerr_popular_series', label: 'Seerr Popular Series' },
        { type: 'seerr_upcoming_series', label: 'Seerr Upcoming Series' },
        { type: 'seerr_trending', label: 'Seerr Trending' },
        { type: 'seerr_movie_genres', label: 'Seerr Movie Genres' },
        { type: 'seerr_studios', label: 'Seerr Studios' },
        { type: 'seerr_series_genres', label: 'Seerr Series Genres' },
        { type: 'seerr_networks', label: 'Seerr Networks' },
        { type: 'seerr_watchlist', label: 'Seerr Watchlist' },
        { type: 'imdb_top_250_movies', label: 'IMDB Top 250 Movies' },
        { type: 'imdb_top_250_tv_shows', label: 'IMDB Top 250 Shows' },
        { type: 'imdb_most_popular_movies', label: 'IMDB Most Popular Movies' },
        { type: 'imdb_most_popular_tv_shows', label: 'IMDB Most Popular Shows' },
        { type: 'imdb_lowest_rated_movies', label: 'IMDB Lowest Rated Movies' },
        { type: 'tmdb_popular_movies', label: 'TMDB Popular Movies' },
        { type: 'tmdb_top_rated_movies', label: 'TMDB Top Rated Movies' },
        { type: 'tmdb_now_playing_movies', label: 'TMDB Now Playing Movies' },
        { type: 'tmdb_upcoming_movies', label: 'TMDB Upcoming Movies' },
        { type: 'tmdb_popular_tv', label: 'TMDB Popular TV' },
        { type: 'tmdb_top_rated_tv', label: 'TMDB Top Rated TV' },
        { type: 'tmdb_airing_today_tv', label: 'TMDB Airing Today TV' },
        { type: 'tmdb_on_the_air_tv', label: 'TMDB On The Air TV' },
        { type: 'tmdb_trending_movie_daily', label: 'TMDB Trending Movies (Daily)' },
        { type: 'tmdb_trending_movie_weekly', label: 'TMDB Trending Movies (Weekly)' },
        { type: 'tmdb_trending_tv_daily', label: 'TMDB Trending TV (Daily)' },
        { type: 'tmdb_trending_tv_weekly', label: 'TMDB Trending TV (Weekly)' },
        { type: 'tmdb_trending_all_weekly', label: 'TMDB Trending All (Weekly)' },
        { type: 'radarr_calendar', label: 'Radarr Upcoming' },
        { type: 'sonarr_calendar', label: 'Sonarr Upcoming' },
        { type: 'mdblist_watching_now', label: 'Watching on MDBList' }
    ];

    var HOME_LAYOUT_TABS = [
        { id: 'builtin', label: 'Basics' },
        { id: 'collections', label: 'Collections' },
        { id: 'playlists', label: 'Playlists' },
        { id: 'genres', label: 'Genres' },
        { id: 'seerr', label: 'Seerr' },
        { id: 'external', label: 'External Lists' },
        { id: 'custom', label: 'Custom Lists' }
    ];

    var HOME_LAYOUT_SEERR_TYPES = {
        seerr_shortcuts: true,
        seerr_recent_requests: true,
        seerr_recently_added: true,
        seerr_popular_movies: true,
        seerr_upcoming_movies: true,
        seerr_popular_series: true,
        seerr_upcoming_series: true,
        seerr_trending: true,
        seerr_movie_genres: true,
        seerr_studios: true,
        seerr_series_genres: true,
        seerr_networks: true,
        seerr_watchlist: true,
        radarr_calendar: true,
        sonarr_calendar: true
    };

    function isSeerrHomeSectionType(type) {
        return !!HOME_LAYOUT_SEERR_TYPES[type];
    }

    function isExternalHomeSectionType(type) {
        return /^(imdb|tmdb)_/.test(type) || type === 'mdblist_watching_now';
    }

    // A genre, collection or playlist row only shows for the user when its category
    // is on, so adding one here switches the category on.
    var HOME_LAYOUT_ROW_TOGGLES = {
        collections: '#DefaultDisplayCollectionsRows',
        playlists: '#DefaultDisplayPlaylistsRows',
        genres: '#DefaultDisplayGenresRows'
    };

    function getHomeLayoutState(view) {
        if (!view.__moonfinHomeLayout) {
            view.__moonfinHomeLayout = {
                sections: [],
                selectedIndex: null,
                activeTab: 'builtin',
                search: '',
                available: { builtin: [], collections: [], playlists: [], genres: [], seerr: [], external: [] },
                customList: { sortOrder: 'desc', editingSection: null, busy: false }
            };
        }
        return view.__moonfinHomeLayout;
    }

    function homeSectionDefinition(type) {
        return HOME_SECTION_DEFINITIONS.find(function (row) { return row.type === type; }) || null;
    }

    function homeSectionLabel(section) {
        if (!section) return 'Unknown row';
        if (section.kind === 'pluginDynamic') {
            return section.pluginDisplayText || section.pluginSection || 'Dynamic row';
        }
        var definition = homeSectionDefinition(section.type);
        return definition ? definition.label : (section.type || 'Unknown row');
    }

    function homeSectionMeta(section) {
        if (!section) return 'Basics';
        if (section.kind !== 'pluginDynamic') {
            return isSeerrHomeSectionType(section.type) ? 'Seerr' : (isExternalHomeSectionType(section.type) ? 'External Lists' : 'Basics');
        }
        if (section.pluginSource === 'collections') return 'Collection';
        if (section.pluginSource === 'playlists') return 'Playlist';
        if (section.pluginSource === 'genres') return 'Genre';
        if (section.pluginSource === 'hss') return 'HSS';
        if (section.pluginSource === 'custom') return 'Custom List';
        return 'Dynamic';
    }

    function homeSectionBadgeClass(section) {
        if (!section || section.kind !== 'pluginDynamic') {
            if (section && isSeerrHomeSectionType(section.type)) return 'homeLayoutBadge-seerr';
            if (section && isExternalHomeSectionType(section.type)) return 'homeLayoutBadge-external';
            return 'homeLayoutBadge-builtin';
        }
        if (section.pluginSource === 'collections') return 'homeLayoutBadge-collections';
        if (section.pluginSource === 'playlists') return 'homeLayoutBadge-playlists';
        if (section.pluginSource === 'genres') return 'homeLayoutBadge-genres';
        if (section.pluginSource === 'custom') return 'homeLayoutBadge-custom';
        return 'homeLayoutBadge-dynamic';
    }

    function homeSectionKey(section) {
        if (!section) return '';
        if (section.kind === 'pluginDynamic') {
            return [
                'pluginDynamic',
                section.pluginSource || '',
                section.pluginSection || '',
                section.pluginAdditionalData || ''
            ].join(':');
        }
        return 'builtin:' + (section.type || '');
    }

    function candidateKey(candidate) {
        return candidate ? candidate.key : '';
    }

    function currentHomeLayoutKeys(state) {
        var keys = {};
        state.sections.forEach(function (section) {
            keys[homeSectionKey(section)] = true;
        });
        return keys;
    }

    function cloneHomeSection(section) {
        return JSON.parse(JSON.stringify(section));
    }

    function renumberHomeLayoutSections(state) {
        state.sections.forEach(function (section, index) {
            section.enabled = true;
            section.order = index;
        });
    }

    function legacyOrderToHomeSections(savedIds) {
        if (!savedIds || savedIds.length === 0) return [];
        return savedIds.reduce(function (result, id) {
            var definition = homeSectionDefinition(id);
            if (!definition) return result;
            result.push({
                kind: 'builtin',
                type: definition.type,
                enabled: true,
                order: result.length
            });
            return result;
        }, []);
    }

    function normalizeHomeSections(savedSections, legacyOrder) {
        var source = Array.isArray(savedSections) && savedSections.length > 0
            ? savedSections
            : legacyOrderToHomeSections(legacyOrder);
        var seen = {};
        var ordered = [];

        source.slice().sort(function (a, b) {
            return (a.order == null ? 0 : a.order) - (b.order == null ? 0 : b.order);
        }).forEach(function (section) {
            if (!section) return;
            var normalized;
            if (section.kind === 'pluginDynamic') {
                normalized = {
                    kind: 'pluginDynamic',
                    type: 'none',
                    enabled: section.enabled !== false,
                    order: ordered.length,
                    serverId: section.serverId || '',
                    pluginSource: section.pluginSource || 'hss',
                    pluginSection: section.pluginSection || '',
                    pluginAdditionalData: section.pluginAdditionalData || '',
                    pluginDisplayText: section.pluginDisplayText || section.pluginSection || 'Dynamic row'
                };
            } else {
                if (section.enabled === false) return;
                var definition = homeSectionDefinition(section.type);
                if (!definition) return;
                normalized = {
                    kind: 'builtin',
                    type: definition.type,
                    enabled: true,
                    order: ordered.length
                };
            }

            var key = homeSectionKey(normalized);
            if (seen[key]) return;
            seen[key] = true;
            ordered.push(normalized);
        });

        return ordered;
    }

    function createBuiltinCandidate(definition) {
        return {
            key: 'builtin:' + definition.type,
            tab: 'builtin',
            label: definition.label,
            meta: homeSectionMeta({ kind: 'builtin', type: definition.type }),
            section: {
                kind: 'builtin',
                type: definition.type,
                enabled: true,
                order: 0
            }
        };
    }

    function createDynamicCandidate(tab, source, sectionName, id, label, meta, serverId) {
        return {
            key: ['pluginDynamic', source, sectionName, id || ''].join(':'),
            tab: tab,
            label: label || 'Untitled',
            meta: meta,
            section: {
                kind: 'pluginDynamic',
                type: 'none',
                enabled: true,
                order: 0,
                serverId: serverId || '',
                pluginSource: source,
                pluginSection: sectionName,
                pluginAdditionalData: id || '',
                pluginDisplayText: label || 'Untitled'
            }
        };
    }

    function initializeHomeLayoutAvailableRows(state) {
        state.available.builtin = HOME_SECTION_DEFINITIONS
            .filter(function (definition) { return !isSeerrHomeSectionType(definition.type) && !isExternalHomeSectionType(definition.type); })
            .map(createBuiltinCandidate);
        state.available.seerr = HOME_SECTION_DEFINITIONS
            .filter(function (definition) { return isSeerrHomeSectionType(definition.type); })
            .map(createBuiltinCandidate);
        state.available.external = HOME_SECTION_DEFINITIONS
            .filter(function (definition) { return isExternalHomeSectionType(definition.type); })
            .map(createBuiltinCandidate);
    }

    function getHomeLayoutInsertIndex(state) {
        var count = state.sections.length;
        var selected = state.selectedIndex;
        if (selected == null || selected < 0 || selected >= count) return count;
        return selected + 1;
    }

    function addHomeLayoutCandidate(view, candidate) {
        if (!candidate) return;
        var state = getHomeLayoutState(view);
        var keys = currentHomeLayoutKeys(state);
        if (keys[candidateKey(candidate)]) return;
        var section = cloneHomeSection(candidate.section);
        var toggle = HOME_LAYOUT_ROW_TOGGLES[section.pluginSource];
        if (toggle) {
            setNullableBoolSelect(view, toggle, true);
            applyFieldDependencies(view);
        }
        var insertIndex = getHomeLayoutInsertIndex(state);
        state.sections.splice(insertIndex, 0, section);
        state.selectedIndex = insertIndex;
        renumberHomeLayoutSections(state);
        renderHomeSectionsEditor(view);
        scrollSelectedHomeLayoutRowIntoView(view);
    }

    function removeHomeLayoutSection(view, index) {
        var state = getHomeLayoutState(view);
        if (index < 0 || index >= state.sections.length) return;
        if (state.sections[index] === customListState(view).editingSection) {
            resetCustomListForm(view);
        }
        state.sections.splice(index, 1);
        if (state.sections.length === 0) {
            state.selectedIndex = null;
        } else if (state.selectedIndex === index) {
            state.selectedIndex = Math.min(index, state.sections.length - 1);
        } else if (state.selectedIndex > index) {
            state.selectedIndex -= 1;
        }
        renumberHomeLayoutSections(state);
        renderHomeSectionsEditor(view);
    }

    function moveHomeLayoutSection(view, from, to) {
        var state = getHomeLayoutState(view);
        state.sections.splice(to, 0, state.sections.splice(from, 1)[0]);
        state.selectedIndex = to;
        renumberHomeLayoutSections(state);
        renderHomeSectionsEditor(view);
    }

    function renderHomeLayoutTabs(view) {
        var state = getHomeLayoutState(view);
        var tabs = view.querySelector('#DefaultHomeAvailableTabs');
        if (!tabs) return;
        tabs.innerHTML = '';
        HOME_LAYOUT_TABS.forEach(function (tab) {
            var button = document.createElement('button');
            button.type = 'button';
            button.className = 'homeLayoutTabButton' + (state.activeTab === tab.id ? ' is-active' : '');
            button.dataset.tab = tab.id;
            button.textContent = tab.label;
            tabs.appendChild(button);
        });
    }

    function renderHomeLayoutRows(view) {
        var state = getHomeLayoutState(view);
        var container = view.querySelector('#DefaultHomeRowOrder');
        if (!container) return;
        container.innerHTML = '';

        if (state.sections.length === 0) {
            container.innerHTML = '<div class="homeLayoutEmpty">No default rows configured. Add rows from the catalog.</div>';
            return;
        }

        state.sections.forEach(function (section, index) {
            var editable = isCustomListSection(section);
            var row = document.createElement('div');
            row.className = 'homeLayoutRow moonfinOrderRow' +
                (editable ? ' has-edit' : '') +
                (state.selectedIndex === index ? ' is-selected' : '');
            row.dataset.index = String(index);
            row.innerHTML = DRAG_GRIP +
                '<div class="homeLayoutRowText">' +
                '<div class="homeLayoutRowTitle">' + esc(homeSectionLabel(section)) + '</div>' +
                '<span class="homeLayoutBadge ' + homeSectionBadgeClass(section) + '">' + esc(homeSectionMeta(section)) + '</span>' +
                '</div>' +
                (editable ? '<button type="button" class="homeLayoutIconButton" data-action="edit" title="Edit">&#x270E;</button>' : '') +
                ROW_ARROWS +
                '<button type="button" class="homeLayoutIconButton" data-action="remove" title="Remove">&#x2715;</button>';
            container.appendChild(row);
        });
    }

    function renderHomeAvailableRows(view) {
        var state = getHomeLayoutState(view);
        var container = view.querySelector('#DefaultHomeAvailableRows');
        if (!container) return;
        var tab = state.activeTab;

        // Custom lists are made with a form rather than picked from a catalog.
        var isCustomTab = tab === 'custom';
        var customForm = view.querySelector('#DefaultHomeCustomListForm');
        var searchInput = view.querySelector('#DefaultHomeAvailableSearch');
        container.style.display = isCustomTab ? 'none' : '';
        if (searchInput) searchInput.style.display = isCustomTab ? 'none' : '';
        if (customForm) customForm.style.display = isCustomTab ? '' : 'none';
        if (isCustomTab) {
            refreshCustomListForm(view);
            return;
        }

        var search = (state.search || '').toLowerCase();
        var keys = currentHomeLayoutKeys(state);
        var candidates = (state.available[tab] || []).filter(function (candidate) {
            if (!search) return true;
            return (candidate.label || '').toLowerCase().indexOf(search) !== -1
                || (candidate.meta || '').toLowerCase().indexOf(search) !== -1;
        });

        container.innerHTML = '';
        if (candidates.length === 0) {
            container.innerHTML = '<div class="homeLayoutEmpty">No rows found.</div>';
            return;
        }

        candidates.forEach(function (candidate) {
            var added = !!keys[candidateKey(candidate)];
            var row = document.createElement('div');
            row.className = 'homeAvailableRow' + (added ? ' is-added' : '');
            row.dataset.key = candidate.key;
            row.innerHTML =
                '<div class="homeAvailableRowText">' +
                '<div class="homeAvailableRowTitle">' + esc(candidate.label) + '</div>' +
                '</div>' +
                '<button type="button" class="homeLayoutAddButton" data-action="add"' + (added ? ' disabled' : '') + '>Add</button>';
            container.appendChild(row);
        });
    }

    function scrollSelectedHomeLayoutRowIntoView(view) {
        window.setTimeout(function () {
            var container = view.querySelector('#DefaultHomeRowOrder');
            if (!container) return;
            var selected = container.querySelector('.homeLayoutRow.is-selected');
            if (!selected) return;
            selected.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        }, 0);
    }

    function renderHomeSectionsEditor(view) {
        renderHomeLayoutRows(view);
        renderHomeLayoutTabs(view);
        renderHomeAvailableRows(view);
    }

    function findHomeLayoutCandidate(view, key) {
        var state = getHomeLayoutState(view);
        var candidates = state.available[state.activeTab] || [];
        for (var i = 0; i < candidates.length; i++) {
            if (candidates[i].key === key) return candidates[i];
        }
        return null;
    }

    function loadHomeSectionsEditor(view, savedSections, legacyOrder) {
        var state = getHomeLayoutState(view);
        initializeHomeLayoutAvailableRows(state);
        state.sections = normalizeHomeSections(savedSections, legacyOrder);
        state.selectedIndex = state.sections.length > 0 ? state.sections.length - 1 : null;
        renumberHomeLayoutSections(state);
        bindHomeLayoutEditorEvents(view);
        bindCustomListForm(view);
        resetCustomListForm(view);
        renderHomeSectionsEditor(view);
        loadHomeLayoutDynamicRows(view);
    }

    function bindHomeLayoutEditorEvents(view) {
        var state = getHomeLayoutState(view);
        var layout = view.querySelector('#DefaultHomeRowOrder');
        var tabs = view.querySelector('#DefaultHomeAvailableTabs');
        var available = view.querySelector('#DefaultHomeAvailableRows');
        var search = view.querySelector('#DefaultHomeAvailableSearch');
        if (layout && !layout.dataset.bound) {
            layout.dataset.bound = 'true';
            bindRowOrder(layout, function (from, to) { moveHomeLayoutSection(view, from, to); });
            layout.addEventListener('click', function (event) {
                var row = event.target.closest('.homeLayoutRow');
                if (!row || event.target.closest('[data-dir], .moonfinGrip')) return;
                var index = parseInt(row.dataset.index, 10);
                var actionButton = event.target.closest('[data-action]');
                if (isNaN(index)) return;
                if (!actionButton) {
                    state.selectedIndex = index;
                    renderHomeSectionsEditor(view);
                    return;
                }
                var action = actionButton.dataset.action;
                if (action === 'edit') editCustomListSection(view, index);
                if (action === 'remove') removeHomeLayoutSection(view, index);
            });
        }

        if (tabs && !tabs.dataset.bound) {
            tabs.dataset.bound = 'true';
            tabs.addEventListener('click', function (event) {
                var button = event.target.closest('.homeLayoutTabButton');
                if (!button) return;
                state.activeTab = button.dataset.tab || 'builtin';
                state.search = '';
                if (search) search.value = '';
                renderHomeSectionsEditor(view);
            });
        }

        if (available && !available.dataset.bound) {
            available.dataset.bound = 'true';
            available.addEventListener('click', function (event) {
                var button = event.target.closest('[data-action="add"]');
                if (!button || button.disabled) return;
                var row = button.closest('.homeAvailableRow');
                if (!row) return;
                addHomeLayoutCandidate(view, findHomeLayoutCandidate(view, row.dataset.key));
            });
        }

        if (search && !search.dataset.bound) {
            search.dataset.bound = 'true';
            search.addEventListener('input', function () {
                state.search = search.value || '';
                renderHomeAvailableRows(view);
            });
        }
    }

    function loadHomeLayoutDynamicRows(view) {
        loadHomeLayoutCollections(view);
        loadHomeLayoutPlaylists(view);
        loadHomeLayoutGenres(view);
    }

    function setHomeLayoutAvailable(view, tab, candidates) {
        var state = getHomeLayoutState(view);
        state.available[tab] = candidates;
        if (state.activeTab === tab) {
            renderHomeAvailableRows(view);
        }
    }

    function loadHomeLayoutCollections(view) {
        var userId = ApiClient.getCurrentUserId();
        var serverId = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        ApiClient.getItems(userId, {
            userId: userId,
            includeItemTypes: 'BoxSet',
            sortBy: 'SortName',
            sortOrder: 'Ascending',
            recursive: true,
            fields: 'PrimaryImageAspectRatio',
            imageTypeLimit: 1,
            enableImageTypes: 'Primary'
        }).then(function (result) {
            var items = result.Items || [];
            setHomeLayoutAvailable(view, 'collections', items.map(function (item) {
                return createDynamicCandidate('collections', 'collections', 'collection', item.Id, item.Name || 'Untitled', 'Collection row', serverId);
            }));
        }).catch(function () {
            setHomeLayoutAvailable(view, 'collections', []);
        });
    }

    function loadHomeLayoutPlaylists(view) {
        var userId = ApiClient.getCurrentUserId();
        var serverId = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        ApiClient.getItems(userId, {
            userId: userId,
            includeItemTypes: 'Playlist',
            sortBy: 'SortName',
            sortOrder: 'Ascending',
            recursive: true,
            fields: 'PrimaryImageAspectRatio',
            imageTypeLimit: 1,
            enableImageTypes: 'Primary'
        }).then(function (result) {
            var items = result.Items || [];
            setHomeLayoutAvailable(view, 'playlists', items.map(function (item) {
                return createDynamicCandidate('playlists', 'playlists', 'playlist', item.Id, item.Name || 'Untitled', 'Playlist row', serverId);
            }));
        }).catch(function () {
            setHomeLayoutAvailable(view, 'playlists', []);
        });
    }

    function mapGenreCandidates(items, serverId) {
        return (items || []).map(function (item) {
            var id = item.id || item.Id;
            var name = item.name || item.Name || 'Untitled';
            return createDynamicCandidate('genres', 'genres', 'genre', id, name, 'Genre row', serverId);
        }).filter(function (candidate) { return !!candidate.section.pluginAdditionalData; });
    }

    function loadEmbyGenresFallback(serverId) {
        var userId = ApiClient.getCurrentUserId();
        var query = '?userId=' + encodeURIComponent(userId)
            + '&sortBy=SortName&sortOrder=Ascending&recursive=true'
            + '&fields=ItemCounts&includeItemTypes=Movie,Series';
        return fetch(serverId + '/Genres' + query, { method: 'GET', headers: moonfinAuthHeaders() })
            .then(function (response) { return response.json(); })
            .then(function (data) { return data.Items || data.items || []; });
    }

    function loadHomeLayoutGenres(view) {
        var serverId = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        fetch(serverId + '/Moonfin/Genres', { method: 'GET', headers: moonfinAuthHeaders() })
            .then(function (response) { return response.json(); })
            .then(function (data) {
                var items = data.Items || data.items || [];
                if (items.length > 0) {
                    setHomeLayoutAvailable(view, 'genres', mapGenreCandidates(items, serverId));
                    return null;
                }
                return loadEmbyGenresFallback(serverId).then(function (fallbackItems) {
                    setHomeLayoutAvailable(view, 'genres', mapGenreCandidates(fallbackItems, serverId));
                });
            }).catch(function () {
                loadEmbyGenresFallback(serverId)
                    .then(function (items) {
                        setHomeLayoutAvailable(view, 'genres', mapGenreCandidates(items, serverId));
                    })
                    .catch(function () {
                        setHomeLayoutAvailable(view, 'genres', []);
                    });
            });
    }

    // ── Custom lists ────────────────────────────────────────────────────────
    // The form mirrors Add Custom Home Row in the apps, and writes the same row they do,
    // so a list an admin adds here loads in every app the way a user's own would.

    var CUSTOM_LIST_TYPES = {
        tmdb: [['user_list', 'List from TMDB List ID or URL'], ['movie_collection', 'Collection from TMDB Collection ID or URL']],
        letterboxd: [['user_diary', 'Diary']],
        mdblist: [['list_url', 'List from URL'], ['user_list', 'List from User ID']]
    };

    var CUSTOM_LIST_SORT_ORDERS = {
        title: [['asc', 'A to Z'], ['desc', 'Z to A']],
        year: [['desc', 'Newest First'], ['asc', 'Earliest First']],
        popularity: [['desc', 'Most Popular First'], ['asc', 'Least Popular First']],
        rating: [['desc', 'Highest First'], ['asc', 'Lowest First']]
    };

    function customListState(view) {
        return getHomeLayoutState(view).customList;
    }

    function customListEl(view, id) {
        return view.querySelector('#' + id);
    }

    function showCustomListEl(view, id, shown) {
        var el = customListEl(view, id);
        if (el) el.style.display = shown ? '' : 'none';
    }

    function isCustomListSection(section) {
        return !!section && section.kind === 'pluginDynamic' && section.pluginSource === 'custom';
    }

    function setCustomListOptions(select, options, value) {
        select.innerHTML = options.map(function (option) {
            return '<option value="' + esc(option[0]) + '">' + esc(option[1]) + '</option>';
        }).join('');
        var known = options.some(function (option) { return option[0] === value; });
        select.value = known ? value : options[0][0];
    }

    function refreshCustomListForm(view, preferredType) {
        var sourceSelect = customListEl(view, 'DefaultCustomListSource');
        var typeSelect = customListEl(view, 'DefaultCustomListType');
        if (!sourceSelect || !typeSelect) return;

        var source = sourceSelect.value;
        var types = CUSTOM_LIST_TYPES[source];
        setCustomListOptions(typeSelect, types, preferredType || typeSelect.value);
        var type = typeSelect.value;
        showCustomListEl(view, 'DefaultCustomListTypeField', types.length > 1);

        showCustomListEl(view, 'DefaultCustomListLetterboxdField', source === 'letterboxd');
        showCustomListEl(view, 'DefaultCustomListTmdbField', source === 'tmdb');
        showCustomListEl(view, 'DefaultCustomListMdblistUrlField', source === 'mdblist' && type === 'list_url');
        showCustomListEl(view, 'DefaultCustomListMdblistUserField', source === 'mdblist' && type !== 'list_url');
        var isCollection = type === 'movie_collection';
        customListEl(view, 'DefaultCustomListTmdbIdLabel').textContent = isCollection ? 'TMDB Collection ID or URL' : 'TMDB List ID or URL';
        customListEl(view, 'DefaultCustomListTmdbId').placeholder = isCollection
            ? '12345 OR https://www.themoviedb.org/collection/12345'
            : '12345 OR https://www.themoviedb.org/list/12345';

        var sortOrders = CUSTOM_LIST_SORT_ORDERS[customListEl(view, 'DefaultCustomListSortBy').value];
        showCustomListEl(view, 'DefaultCustomListSortOrderField', !!sortOrders);
        if (sortOrders) {
            setCustomListOptions(customListEl(view, 'DefaultCustomListSortOrder'), sortOrders, customListState(view).sortOrder);
        }

        showCustomListEl(view, 'DefaultCustomListUserRatingsField', source === 'letterboxd');

        // The server's keys cover users who haven't set their own.
        var tmdbKey = ((customListEl(view, 'TmdbApiKey') || {}).value || '').trim();
        var mdblistKey = ((customListEl(view, 'MdblistApiKey') || {}).value || '').trim();
        var warning = '';
        if (source === 'letterboxd' && !tmdbKey) {
            warning = 'Letterboxd lists need a TMDB API key to resolve their titles. Set one on the Integrations tab, or users need their own.';
        } else if (source === 'tmdb' && !tmdbKey) {
            warning = 'TMDB lists need a TMDB API key. Set one on the Integrations tab, or users need their own.';
        } else if (source === 'mdblist' && !mdblistKey) {
            warning = 'MDBList lists need an MDBList API key. Set one on the Integrations tab, or users need their own.';
        }
        var warningEl = customListEl(view, 'DefaultCustomListKeyWarning');
        warningEl.textContent = warning;
        warningEl.style.display = warning ? '' : 'none';
    }

    function showCustomListResult(view, message, isError) {
        var result = customListEl(view, 'DefaultCustomListResult');
        if (!result) return;
        result.textContent = message || '';
        result.classList.toggle('is-error', !!isError);
        result.style.display = message ? '' : 'none';
    }

    function setCustomListBusy(view, busy) {
        customListState(view).busy = busy;
        customListEl(view, 'DefaultCustomListSave').disabled = busy;
        customListEl(view, 'DefaultCustomListCancel').disabled = busy;
    }

    function updateCustomListButtons(view) {
        var editing = !!customListState(view).editingSection;
        customListEl(view, 'DefaultCustomListSave').textContent = editing ? 'Save Changes' : 'Add to Layout';
        showCustomListEl(view, 'DefaultCustomListCancel', editing);
    }

    function clearCustomListFields(view) {
        ['DefaultCustomListLetterboxdUser', 'DefaultCustomListTmdbId', 'DefaultCustomListMdblistUrl',
            'DefaultCustomListMdblistUser', 'DefaultCustomListMdblistList', 'DefaultCustomListName'].forEach(function (id) {
            customListEl(view, id).value = '';
        });
    }

    function resetCustomListForm(view) {
        if (!customListEl(view, 'DefaultCustomListSource')) return;
        var form = customListState(view);
        form.editingSection = null;
        form.sortOrder = 'desc';
        clearCustomListFields(view);
        customListEl(view, 'DefaultCustomListSource').value = 'tmdb';
        customListEl(view, 'DefaultCustomListSortBy').value = 'none';
        customListEl(view, 'DefaultCustomListUserRatings').checked = false;
        showCustomListResult(view, '', false);
        updateCustomListButtons(view);
        refreshCustomListForm(view, 'user_list');
    }

    function fillCustomListForm(view, section) {
        var rowConfig = {};
        try {
            rowConfig = JSON.parse(section.pluginAdditionalData || '{}') || {};
        } catch (e) {
            rowConfig = {};
        }

        var source = rowConfig.source || 'tmdb';
        var type = rowConfig.type || 'user_list';
        // The apps no longer offer IMDb here and open an old IMDb row as a TMDB list.
        if (source === 'imdb') {
            source = 'tmdb';
            type = 'user_list';
        }
        if (!CUSTOM_LIST_TYPES[source]) source = 'tmdb';
        var params = rowConfig.params || {};

        clearCustomListFields(view);
        customListEl(view, 'DefaultCustomListSource').value = source;
        if (source === 'letterboxd') {
            customListEl(view, 'DefaultCustomListLetterboxdUser').value = params.user || '';
        } else if (source === 'tmdb') {
            customListEl(view, 'DefaultCustomListTmdbId').value = params.id || '';
        } else if (source === 'mdblist') {
            customListEl(view, 'DefaultCustomListMdblistUser').value = params.username || '';
            if (type === 'list_url') {
                customListEl(view, 'DefaultCustomListMdblistUrl').value = params.username && params.listname
                    ? customListSourceUrl(source, type, params)
                    : '';
            } else {
                customListEl(view, 'DefaultCustomListMdblistList').value = params.listname || '';
            }
        }

        var sortBy = rowConfig.sort_by || 'none';
        var sortBySelect = customListEl(view, 'DefaultCustomListSortBy');
        sortBySelect.value = sortBy;
        if (sortBySelect.value !== sortBy) sortBySelect.value = 'none';
        customListState(view).sortOrder = rowConfig.sort_order === 'asc' ? 'asc' : 'desc';
        customListEl(view, 'DefaultCustomListUserRatings').checked = rowConfig.show_user_ratings === true;
        customListEl(view, 'DefaultCustomListName').value = section.pluginDisplayText || '';
        showCustomListResult(view, '', false);
        refreshCustomListForm(view, type);
    }

    function customListParams(view, source, type) {
        var params = {};
        if (source === 'letterboxd') {
            params.user = customListEl(view, 'DefaultCustomListLetterboxdUser').value.trim().toLowerCase();
        } else if (source === 'tmdb') {
            var rawId = customListEl(view, 'DefaultCustomListTmdbId').value.trim();
            if (rawId.indexOf('/') !== -1 || rawId.indexOf('http') === 0) {
                if (rawId.charAt(rawId.length - 1) === '/') rawId = rawId.slice(0, -1);
                var idParts = rawId.split('/');
                rawId = idParts[idParts.length - 1];
            }
            params.id = rawId;
        } else if (source === 'mdblist') {
            if (type === 'list_url') {
                // Takes https://mdblist.com/lists/{username}/{listname} with an optional trailing
                // slash, query or fragment. Anchoring on /lists/ keeps extra path segments out.
                // An official list's movies or shows page, /lists/official/{movies|shows}/{slug},
                // keeps just that type.
                var rawUrl = customListEl(view, 'DefaultCustomListMdblistUrl').value.trim();
                var queryStart = rawUrl.search(/[?#]/);
                if (queryStart >= 0) rawUrl = rawUrl.slice(0, queryStart);
                while (rawUrl.charAt(rawUrl.length - 1) === '/') rawUrl = rawUrl.slice(0, -1);
                var urlParts = rawUrl.split('/').filter(function (part) { return part.length > 0; });
                var parsedUser = '';
                var parsedList = '';
                var parsedType = '';
                var listsIndex = urlParts.lastIndexOf('lists');
                if (listsIndex >= 0 && urlParts.length >= listsIndex + 4 && urlParts[listsIndex + 1].toLowerCase() === 'official'
                    && /^(movies|shows)$/i.test(urlParts[listsIndex + 2])) {
                    parsedUser = 'official';
                    parsedType = urlParts[listsIndex + 2].toLowerCase() === 'movies' ? 'movie' : 'show';
                    parsedList = urlParts[listsIndex + 3];
                } else if (listsIndex >= 0 && urlParts.length >= listsIndex + 3) {
                    parsedUser = urlParts[listsIndex + 1];
                    parsedList = urlParts[listsIndex + 2];
                } else if (urlParts.length >= 2) {
                    parsedList = urlParts[urlParts.length - 1];
                    parsedUser = urlParts[urlParts.length - 2];
                }
                params.username = parsedUser;
                params.listname = parsedList;
                if (parsedType) params.mediatype = parsedType;
            } else {
                params.username = customListEl(view, 'DefaultCustomListMdblistUser').value.trim();
                params.listname = customListEl(view, 'DefaultCustomListMdblistList').value.trim();
            }
        }
        return params;
    }

    function customListSourceUrl(source, type, params) {
        if (source === 'tmdb') {
            return 'https://www.themoviedb.org/' + (type === 'movie_collection' ? 'collection/' : 'list/') + params.id;
        }
        if (source === 'letterboxd') return 'https://letterboxd.com/' + params.user + '/';
        var mediaPath = params.mediatype === 'movie' ? 'movies/' : params.mediatype === 'show' ? 'shows/' : '';
        return 'https://mdblist.com/lists/' + params.username + '/' + mediaPath + params.listname + '/';
    }

    function saveCustomListRow(view) {
        var form = customListState(view);
        if (form.busy) return;
        var name = customListEl(view, 'DefaultCustomListName').value.trim();
        if (!name) {
            showCustomListResult(view, 'Give the row a name first.', true);
            return;
        }

        var source = customListEl(view, 'DefaultCustomListSource').value;
        var type = customListEl(view, 'DefaultCustomListType').value;
        var params = customListParams(view, source, type);
        var additionalData = JSON.stringify({
            source: source,
            type: type,
            params: params,
            sort_by: customListEl(view, 'DefaultCustomListSortBy').value,
            sort_order: form.sortOrder,
            show_user_ratings: customListEl(view, 'DefaultCustomListUserRatings').checked
        });

        // Checked the way the apps check it before saving, so a list that can't load never
        // reaches anyone's home screen.
        var url = ApiClient.getUrl('Moonfin/CustomRows/Items', {
            source: source,
            type: type,
            params: JSON.stringify(params)
        });
        setCustomListBusy(view, true);
        showCustomListResult(view, 'Checking the list...', false);
        fetch(url, { method: 'GET', headers: moonfinAuthHeaders() })
            .then(parseJsonResponse)
            .then(function (payload) {
                if (payload.success === false) throw new Error(payload.error || 'The list could not be fetched.');
                if (!payload.items || payload.items.length === 0) throw new Error('No results returned.');
                setCustomListBusy(view, false);
                commitCustomListRow(view, name, additionalData);
            })
            .catch(function (error) {
                setCustomListBusy(view, false);
                showCustomListResult(view, 'Couldn\'t fetch items from ' + customListSourceUrl(source, type, params) +
                    '. ' + ((error && error.message) || error), true);
            });
    }

    function commitCustomListRow(view, name, additionalData) {
        var state = getHomeLayoutState(view);
        var editing = customListState(view).editingSection;
        var editingIndex = editing ? state.sections.indexOf(editing) : -1;
        var section = {
            kind: 'pluginDynamic',
            type: 'none',
            enabled: true,
            order: 0,
            serverId: 'custom',
            pluginSource: 'custom',
            pluginSection: editingIndex >= 0 && editing.pluginSection ? editing.pluginSection : 'custom_row_' + Date.now(),
            pluginAdditionalData: additionalData,
            pluginDisplayText: name
        };

        if (editingIndex >= 0) {
            state.sections[editingIndex] = section;
            state.selectedIndex = editingIndex;
        } else {
            var insertIndex = getHomeLayoutInsertIndex(state);
            state.sections.splice(insertIndex, 0, section);
            state.selectedIndex = insertIndex;
        }

        renumberHomeLayoutSections(state);
        resetCustomListForm(view);
        showCustomListResult(view, (editingIndex >= 0 ? 'Updated ' : 'Added ') + name + '. Save to keep it.', false);
        renderHomeSectionsEditor(view);
        scrollSelectedHomeLayoutRowIntoView(view);
    }

    function editCustomListSection(view, index) {
        var state = getHomeLayoutState(view);
        var section = state.sections[index];
        if (!isCustomListSection(section)) return;
        customListState(view).editingSection = section;
        fillCustomListForm(view, section);
        updateCustomListButtons(view);
        state.selectedIndex = index;
        state.activeTab = 'custom';
        renderHomeSectionsEditor(view);
    }

    function bindCustomListForm(view) {
        var form = customListEl(view, 'DefaultHomeCustomListForm');
        if (!form || form.dataset.bound) return;
        form.dataset.bound = 'true';

        customListEl(view, 'DefaultCustomListSource').addEventListener('change', function (event) {
            refreshCustomListForm(view, CUSTOM_LIST_TYPES[event.target.value][0][0]);
        });
        customListEl(view, 'DefaultCustomListType').addEventListener('change', function () {
            refreshCustomListForm(view);
        });
        customListEl(view, 'DefaultCustomListSortBy').addEventListener('change', function (event) {
            customListState(view).sortOrder = event.target.value === 'title' ? 'asc' : 'desc';
            refreshCustomListForm(view);
        });
        customListEl(view, 'DefaultCustomListSortOrder').addEventListener('change', function (event) {
            customListState(view).sortOrder = event.target.value;
        });
        customListEl(view, 'DefaultCustomListSave').addEventListener('click', function () {
            saveCustomListRow(view);
        });
        customListEl(view, 'DefaultCustomListCancel').addEventListener('click', function () {
            resetCustomListForm(view);
        });
        // Enter would otherwise submit the whole settings form.
        form.addEventListener('keydown', function (event) {
            if (event.key !== 'Enter' || event.target.tagName !== 'INPUT') return;
            event.preventDefault();
            saveCustomListRow(view);
        });
    }

    function getHomeSectionsValue(view) {
        var state = getHomeLayoutState(view);
        if (state.sections.length === 0) return null;
        renumberHomeLayoutSections(state);
        return state.sections.map(function (section) {
            var isDynamic = section.kind === 'pluginDynamic';
            var result = {
                type: isDynamic ? 'none' : section.type,
                // Dynamic rows stay in the editor when disabled, unlike builtins, so writing
                // them all back as enabled would switch every custom row on.
                enabled: isDynamic ? section.enabled !== false : true,
                order: section.order
            };
            if (isDynamic) {
                result.kind = 'pluginDynamic';
                result.pluginSource = section.pluginSource || 'hss';
                // Custom rows have no server of their own and the client keys them on this,
                // so send the placeholder it uses rather than nothing.
                if (section.serverId) result.serverId = section.serverId;
                else if (result.pluginSource === 'custom') result.serverId = 'custom';
                if (section.pluginSection) result.pluginSection = section.pluginSection;
                if (section.pluginAdditionalData) result.pluginAdditionalData = section.pluginAdditionalData;
                if (section.pluginDisplayText) result.pluginDisplayText = section.pluginDisplayText;
            } else {
                result.kind = 'builtin';
            }
            return result;
        });
    }

    function getHomeRowOrderValue(view, homeSections) {
        var sections = homeSections || getHomeSectionsValue(view) || [];
        var result = [];
        sections.forEach(function (section) {
            if ((section.kind === 'builtin' || !section.kind) && section.enabled && section.type && section.type !== 'none') {
                result.push(section.type);
            }
        });
        return result.length > 0 ? result : null;
    }

    // ── Game cores ──────────────────────────────────────────────────────────

    function refreshCoresStatus(view, state) {
        var statusEl = view.querySelector('#GameCoresStatus');
        if (!statusEl) return;
        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        fetch(serverUrl + '/Moonfin/Games/Cores/Status', { headers: moonfinAuthHeaders() })
            .then(function (r) { return r.json(); })
            .then(function (s) {
                if (s.downloading) {
                    statusEl.textContent = 'Downloading cores... (' + (s.filesInstalled || 0) + ' files so far)';
                    if (!state.timer) state.timer = setInterval(function () { refreshCoresStatus(view, state); }, 4000);
                    return;
                }
                if (state.timer) { clearInterval(state.timer); state.timer = null; }
                if (s.installed) { statusEl.textContent = 'Installed on server (offline ready).'; }
                else if (s.state === 'failed') { statusEl.textContent = 'Download failed: ' + (s.error || 'unknown error'); }
                else { statusEl.textContent = 'Using EmulatorJS CDN (no local cores).'; }
            })
            .catch(function () { statusEl.textContent = ''; });
    }

    function initGameCores(view, state) {
        var uploadBtn = view.querySelector('#GameCoresUploadBtn');
        if (uploadBtn && uploadBtn.dataset.wired !== '1') {
            uploadBtn.dataset.wired = '1';
            uploadBtn.addEventListener('click', function () {
                var fileInput = view.querySelector('#GameCoresFile');
                var statusEl = view.querySelector('#GameCoresStatus');
                var file = fileInput && fileInput.files ? fileInput.files[0] : null;
                if (!file) { if (statusEl) statusEl.textContent = 'Choose a .zip file first.'; return; }
                var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
                var headers = moonfinAuthHeaders();
                headers['Content-Type'] = 'application/octet-stream';
                if (statusEl) statusEl.textContent = 'Uploading cores zip... (this can take a while)';
                uploadBtn.disabled = true;
                fetch(serverUrl + '/Moonfin/Games/Cores/Upload', { method: 'POST', headers: headers, body: file })
                    .then(function () { refreshCoresStatus(view, state); })
                    .catch(function () { if (statusEl) statusEl.textContent = 'Upload failed.'; })
                    .finally(function () { uploadBtn.disabled = false; });
            });
        }
        refreshCoresStatus(view, state);
    }

    // ── Uploaded themes ─────────────────────────────────────────────────────

    function formatThemeSize(bytes) {
        var value = Number(bytes || 0);
        if (!isFinite(value) || value < 1024) return Math.max(0, Math.round(value)) + ' B';
        if (value < (1024 * 1024)) return (value / 1024).toFixed(1) + ' KB';
        return (value / (1024 * 1024)).toFixed(2) + ' MB';
    }

    function formatThemeUploadedAt(value) {
        if (!value) return 'Unknown date';
        var date = new Date(value);
        if (isNaN(date.getTime())) return 'Unknown date';
        return date.toLocaleString();
    }

    function setThemeUploadResult(view, message, color) {
        var result = view.querySelector('#AdminThemeUploadResult');
        if (!result) return;
        if (!message) { result.style.display = 'none'; result.textContent = ''; return; }
        result.style.display = '';
        result.style.color = color || 'rgba(128,128,128,0.85)';
        result.style.whiteSpace = 'pre-line';
        result.textContent = message;
    }

    function setSelectedThemeFileLabel(view, file) {
        var label = view.querySelector('#AdminThemeChosenFile');
        if (!label) return;
        label.textContent = file ? (file.name + ' (' + formatThemeSize(file.size) + ')') : 'No file selected';
    }

    function getAdminThemesFromPayload(payload) {
        if (!payload) return [];
        if (Array.isArray(payload.items)) return payload.items;
        if (Array.isArray(payload.Items)) return payload.Items;
        return [];
    }

    // The App Theme default's built-in options, with the reserved id each one also writes as
    // customThemeId so every app reads the pick.
    var BUILT_IN_THEME_IDS = { moonfin: 'moonfin', neonPulse: 'neon_pulse', glass: 'glass', eightbitHero: '8bit_hero' };

    function builtInThemeFor(id) {
        return Object.keys(BUILT_IN_THEME_IDS).filter(function (key) { return BUILT_IN_THEME_IDS[key] === id; })[0] || null;
    }

    // The select value for a stored pick. A reserved customThemeId is a built-in pick.
    function themeSelectValue(defaults) {
        var id = defaults.customThemeId;
        if (!id) return defaults.visualTheme;
        return builtInThemeFor(id) || 'custom:' + id;
    }

    // Uploaded themes join the App Theme default as "custom:<id>", stored as customThemeId.
    // One under a reserved id can't be picked, since apps load the built-in theme instead.
    function fillUploadedThemes(view, items) {
        var select = view.querySelector('#DefaultVisualTheme');
        var group = view.querySelector('#MoonfinUploadedThemes');
        if (!group) {
            group = document.createElement('optgroup');
            group.id = 'MoonfinUploadedThemes';
            group.label = 'Uploaded';
            select.appendChild(group);
        }
        var current = select.value;
        group.innerHTML = '';
        (items || []).forEach(function (item) {
            var id = item.id || item.Id;
            if (!id) return;
            var option = document.createElement('option');
            option.value = 'custom:' + id;
            option.textContent = item.displayName || item.DisplayName || id;
            if (builtInThemeFor(id)) {
                option.disabled = true;
                option.textContent += ' (id taken by a built-in theme)';
            }
            group.appendChild(option);
        });
        group.hidden = !group.children.length;
        select.value = current;
    }

    function renderAdminThemesList(view, items) {
        fillUploadedThemes(view, items);
        var container = view.querySelector('#AdminThemesList');
        if (!container) return;
        if (!items || items.length === 0) {
            container.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.55);font-size:0.9em;">No uploaded themes yet.</div>';
            return;
        }
        var html = '';
        items.forEach(function (item) {
            var id = item.id || item.Id || '';
            var displayName = item.displayName || item.DisplayName || id;
            var sizeBytes = item.sizeBytes != null ? item.sizeBytes : item.SizeBytes;
            var uploadedAt = item.uploadedAtUtc || item.UploadedAtUtc;
            var checksum = item.checksumSha256 || item.ChecksumSha256 || '';
            html += '<div style="display:flex;align-items:flex-start;gap:10px;padding:8px;border:1px solid rgba(128,128,128,0.08);border-radius:4px;margin-bottom:6px;background:rgba(128,128,128,0.02);">' +
                '<div style="flex:1;min-width:0;">' +
                '<div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">' +
                '<strong style="font-size:0.95em;color:rgba(128,128,128,0.95);">' + esc(displayName) + '</strong></div>' +
                '<div style="font-size:0.8em;color:rgba(128,128,128,0.65);margin-top:4px;">ID: <code>' + esc(id) + '</code></div>' +
                (builtInThemeFor(id)
                    ? '<div style="font-size:0.8em;color:#f0ad4e;margin-top:4px;">This id now belongs to a built-in theme, so apps never load this upload. Delete it, then upload it again under another id.</div>'
                    : '') +
                '<div style="font-size:0.78em;color:rgba(128,128,128,0.52);margin-top:3px;">' +
                'Uploaded: ' + esc(formatThemeUploadedAt(uploadedAt)) +
                ' &bull; Size: ' + esc(formatThemeSize(sizeBytes)) +
                (checksum ? ' &bull; SHA256: ' + esc(checksum.slice(0, 12)) : '') +
                '</div></div>' +
                '<button type="button" class="adminThemeDownloadBtn" data-theme-id="' + esc(id) + '" title="Download theme" style="background:none;border:1px solid rgba(128,128,128,0.5);color:inherit;border-radius:4px;padding:2px 8px;cursor:pointer;line-height:1.1;">Download</button>' +
                '<button type="button" class="adminThemeDeleteBtn" data-theme-id="' + esc(id) + '" title="Delete theme" style="background:none;border:1px solid rgba(239,68,68,0.6);color:#ef4444;border-radius:4px;padding:2px 8px;cursor:pointer;line-height:1.1;">&#x2715;</button>' +
                '</div>';
        });
        container.innerHTML = html;
    }

    function loadAdminThemesList(view) {
        var container = view.querySelector('#AdminThemesList');
        if (!container) return;
        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        container.innerHTML = '<div style="padding:8px;color:rgba(128,128,128,0.55);font-size:0.9em;">Loading uploaded themes...</div>';
        fetch(serverUrl + '/Moonfin/Admin/Themes', { method: 'GET', headers: moonfinAuthHeaders() })
            .then(parseJsonResponse)
            .then(function (payload) { renderAdminThemesList(view, getAdminThemesFromPayload(payload)); })
            .catch(function (error) {
                container.innerHTML = '<div style="padding:8px;color:#d9534f;font-size:0.9em;">' +
                    esc((error && error.message) ? error.message : 'Failed to load uploaded themes.') + '</div>';
            });
    }

    function clearSelectedThemeFile(view) {
        var fileInput = view.querySelector('#AdminThemeFileInput');
        var uploadButton = view.querySelector('#AdminThemeUploadBtn');
        if (fileInput) fileInput.value = '';
        if (uploadButton) uploadButton.disabled = true;
        setSelectedThemeFileLabel(view, null);
    }

    function uploadSelectedThemeFile(view) {
        var fileInput = view.querySelector('#AdminThemeFileInput');
        var uploadButton = view.querySelector('#AdminThemeUploadBtn');
        var file = fileInput && fileInput.files ? fileInput.files[0] : null;
        if (!file) { setThemeUploadResult(view, 'Select a JSON file first.', '#d9534f'); return; }
        uploadButton.disabled = true;
        setThemeUploadResult(view, '', '');
        file.text()
            .then(function (raw) {
                var payload;
                try { payload = JSON.parse(raw); } catch (error) { throw new Error('Invalid JSON file.'); }
                if (!payload || typeof payload !== 'object' || Array.isArray(payload)) {
                    throw new Error('Theme file must contain a JSON object.');
                }
                // The file goes up as written, so the server keeps its formatting and measures its real size.
                var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
                return fetch(serverUrl + '/Moonfin/Admin/Themes', {
                    method: 'POST',
                    headers: moonfinAuthHeaders(),
                    body: file
                });
            })
            .then(parseJsonResponse)
            .then(function (payload) {
                var item = payload.item || payload.Item || {};
                var displayName = item.displayName || item.DisplayName || 'Theme';
                var warnings = Array.isArray(payload.warnings) ? payload.warnings : [];
                if (warnings.length) {
                    setThemeUploadResult(view, 'Uploaded "' + displayName + '", with warnings. Apps still load it.\n- ' + warnings.join('\n- '), '#f0ad4e');
                } else {
                    setThemeUploadResult(view, 'Uploaded "' + displayName + '" successfully.', '#52b54b');
                }
                clearSelectedThemeFile(view);
                loadAdminThemesList(view);
            })
            .catch(function (error) {
                var message = (error && error.message) ? error.message : 'Upload failed.';
                if (error && error.payload && Array.isArray(error.payload.errors) && error.payload.errors.length > 0) {
                    message = error.payload.errors.join(' | ');
                }
                setThemeUploadResult(view, message, '#d9534f');
            })
            .finally(function () {
                if (uploadButton && !(fileInput && fileInput.files && fileInput.files.length)) {
                    uploadButton.disabled = true;
                }
            });
    }

    function downloadUploadedTheme(view, themeId) {
        if (!themeId) return;
        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        setThemeUploadResult(view, '', '');
        fetch(serverUrl + '/Moonfin/Admin/Themes/' + encodeURIComponent(themeId), { method: 'GET', headers: moonfinAuthHeaders() })
            .then(function (response) { return response.ok ? response.blob() : parseJsonResponse(response); })
            .then(function (blob) {
                var link = document.createElement('a');
                link.href = URL.createObjectURL(blob);
                link.download = themeId + '.theme.json';
                link.click();
                setTimeout(function () { URL.revokeObjectURL(link.href); }, 0);
            })
            .catch(function (error) { setThemeUploadResult(view, (error && error.message) ? error.message : 'Download failed.', '#d9534f'); });
    }

    function deleteUploadedTheme(view, themeId) {
        if (!themeId) return;
        if (!window.confirm('Delete uploaded theme "' + themeId + '" from the plugin?')) return;
        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        setThemeUploadResult(view, '', '');
        fetch(serverUrl + '/Moonfin/Admin/Themes/' + encodeURIComponent(themeId), {
            method: 'DELETE',
            headers: moonfinAuthHeaders()
        })
            .then(parseJsonResponse)
            .then(function () { setThemeUploadResult(view, 'Deleted "' + themeId + '".', '#52b54b'); loadAdminThemesList(view); })
            .catch(function (error) { setThemeUploadResult(view, (error && error.message) ? error.message : 'Delete failed.', '#d9534f'); });
    }

    // ── Load / save ─────────────────────────────────────────────────────────

    // Load and save hide the spinner on their last line, so without this a
    // throw anywhere above leaves the page spinning with nothing on screen.
    function reportConfigError(error) {
        loading.hide();
        var message = error && error.message ? error.message : 'The Moonfin settings page hit an error. Check the browser console.';
        if (Dashboard.alert) Dashboard.alert(message);
        console.error('Moonfin config page error:', error);
    }

    function loadConfigBackupStatus(view) {
        var banner = view.querySelector('#MoonfinConfigResetBanner');
        ApiClient.getJSON(ApiClient.getUrl('Moonfin/Admin/ConfigBackup')).then(function (status) {
            if (!status || !status.looksReset) {
                banner.style.display = 'none';
                return;
            }
            view.querySelector('#MoonfinConfigBackupPath').textContent = status.backupPath || 'the Moonfin data folder';
            banner.style.display = '';
        }, function () {
            banner.style.display = 'none';
        });
    }

    function restoreConfigFromBackup(view) {
        if (!window.confirm('Copy the backup over the current Moonbase settings? The server has to be restarted afterwards.')) {
            return;
        }
        var button = view.querySelector('#MoonfinRestoreConfigBtn');
        var result = view.querySelector('#MoonfinRestoreConfigResult');
        button.disabled = true;
        ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('Moonfin/Admin/RestoreConfig'), dataType: 'json' }).then(function (response) {
            result.style.display = '';
            result.textContent = (response && response.message) || 'Configuration restored. Restart the server for it to take effect.';
        }, function () {
            button.disabled = false;
            result.style.display = '';
            result.textContent = 'Couldn\'t restore the backup. Check the server log for details.';
        });
    }

    // The wording editor is built from the server's own list, so new kinds of notification show up
    // here without a page change.
    function loadNotificationTemplates(view, saved) {
        var host = startPicker(view, '#NotificationTemplateEditor');
        if (!host) return;
        ApiClient.ajax({ type: 'GET', url: ApiClient.getUrl('Moonfin/Notifications/Templates'), dataType: 'json' }).then(function (templates) {
            host.innerHTML = '';
            (templates || []).forEach(function (t) {
                var mine = saved.filter(function (o) { return o.Key === t.key; })[0] || {};
                var block = document.createElement('div');
                block.setAttribute('data-template-key', t.key);
                block.style.margin = '0 0 1.4em';
                var heading = document.createElement('div');
                heading.className = 'inputLabel';
                heading.style.fontWeight = '600';
                heading.textContent = t.label;
                block.appendChild(heading);
                [['Title', t.title, mine.Title], ['Body', t.body, mine.Body]].forEach(function (field) {
                    var input = document.createElement('input');
                    input.type = 'text';
                    input.className = 'emby-input moonfinTemplate' + field[0];
                    input.setAttribute('aria-label', t.label + ' ' + field[0].toLowerCase());
                    input.placeholder = field[1];
                    input.value = field[2] || '';
                    input.style.width = '100%';
                    input.style.marginTop = '0.4em';
                    block.appendChild(input);
                });
                var help = document.createElement('div');
                help.className = 'fieldDescription';
                help.textContent = 'Placeholders: ' + (t.placeholders || []).map(function (p) { return '{' + p + '}'; }).join(' ');
                block.appendChild(help);
                host.appendChild(block);
            });
        }, function () {
            host.innerHTML = '<div class="fieldDescription">Couldn\'t load the notification list. Reload the page to try again.</div>';
        });
    }

    // Only non-blank overrides are kept.
    function readNotificationTemplates(view, saved) {
        if (view.querySelector('#NotificationTemplateEditor').dataset.edited !== 'true') return saved;
        var result = [];
        Array.prototype.forEach.call(view.querySelectorAll('#NotificationTemplateEditor [data-template-key]'), function (block) {
            var title = block.querySelector('.moonfinTemplateTitle').value.trim();
            var body = block.querySelector('.moonfinTemplateBody').value.trim();
            if (title || body) {
                result.push({ Key: block.getAttribute('data-template-key'), Title: title || null, Body: body || null });
            }
        });
        return result;
    }

    function loadWebhookProvisioningStatus(view) {
        var note = view.querySelector('#WebhookProvisioningStatus');
        note.textContent = '';
        ApiClient.getJSON(ApiClient.getUrl('Moonfin/Notifications/WebhookInfo')).then(function (info) {
            var msg = 'Webhook provisioning status: ' + (info && info.status ? info.status : 'Unknown') + '.';
            if (info && info.message) {
                msg += ' ' + info.message;
            }
            if (info && typeof info.currentTypes === 'number') {
                msg += ' Current event types in Seerr: ' + info.currentTypes
                    + ' (4062 = the six request events plus the four issue events).';
            } else if (info && info.currentTypes === null) {
                msg += ' Current event types in Seerr couldn\'t be read.';
            }
            if (info && info.likelyUnreachable) {
                msg += ' The server could only find a loopback address, which Seerr likely can\'t reach.'
                    + ' Set the Public Server URL under Web Client.';
            }
            note.textContent = msg;
        }, function () {
            note.textContent = '';
        });
    }

    function reprovisionWebhook(view) {
        var btn = view.querySelector('#ReprovisionWebhookBtn');
        btn.disabled = true;
        ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('Moonfin/Notifications/Reprovision') }).then(function () {
            loadWebhookProvisioningStatus(view);
        }, function () {
            view.querySelector('#WebhookProvisioningStatus').textContent = 'Re-provisioning failed.';
        }).then(function () {
            btn.disabled = false;
        });
    }

    // The settings as last loaded or saved, the way the form reads them. Null until they've loaded.
    var savedForm = null;
    // The page while it's open, since the dashboard can keep it around after.
    var openView = null;

    // Counts fields rather than settings, since some fields hold more than one.
    function countUnsaved(view) {
        if (!savedForm) return 0;
        var changed = {};
        var now = readForm(view, savedForm);
        function differs(a, b) {
            return canonicalJson(isSetDefault(a) ? a : null) !== canonicalJson(isSetDefault(b) ? b : null);
        }
        Object.keys(now).forEach(function (key) {
            if (key !== 'DefaultUserSettings' && key !== 'DefaultDeviceSettings' && differs(savedForm[key], now[key])) changed[key] = true;
        });
        function profilesOf(form) {
            return Object.assign({ global: form.DefaultUserSettings }, form.DefaultDeviceSettings);
        }
        var before = profilesOf(savedForm);
        var after = profilesOf(now);
        function onDevice(profiles, name, key) {
            var own = (profiles[name] || {})[key];
            return isSetDefault(own) ? own : profiles.global[key];
        }
        DEFAULTS_PROFILE_NAMES.forEach(function (name) {
            Object.keys(Object.assign({}, before[name], after[name])).forEach(function (key) {
                // A device value that matches Global is saved as not set, which changes nothing on the device.
                if (differs((before[name] || {})[key], (after[name] || {})[key])
                    && differs(onDevice(before, name, key), onDevice(after, name, key))) {
                    changed[name + ' ' + settingFieldId(key)] = true;
                }
            });
        });
        userEdits(view).forEach(function (edit) {
            Object.keys(edit.set).concat(edit.unset).forEach(function (key) {
                changed['user ' + edit.profile + ' ' + settingFieldId(key)] = true;
            });
        });
        return Object.keys(changed).length;
    }

    function refreshUnsaved(view) {
        var note = view.querySelector('.moonfinUnsaved');
        var count = countUnsaved(view);
        var text = count ? plural(count, 'setting') + ' changed, not saved yet' : '';
        if (note.textContent !== text) note.textContent = text;
    }

    // For browsers without the Navigation API, where the dashboard is already closing the page and can't be stopped.
    function offerSave(view) {
        var count = countUnsaved(view);
        if (count && window.confirm('Save your changes before leaving? You changed ' + plural(count, 'setting') + '.')) {
            var save = new Event('submit', { cancelable: true });
            save.leaving = true;
            view.querySelector('#MoonfinConfigForm').dispatchEvent(save);
        }
        savedForm = null;
    }

    window.addEventListener('beforeunload', function (e) {
        if (!openView || !countUnsaved(openView)) return;
        e.preventDefault();
        e.returnValue = '';
    });
    // Popups and downloads fire this too, and neither leaves the page.
    if (window.navigation) navigation.addEventListener('navigate', function (e) {
        if (!e.cancelable || e.downloadRequest != null || e.destination.url === location.href) return;
        var count = openView ? countUnsaved(openView) : 0;
        if (!count) return;
        if (window.confirm('Leave without saving? You changed ' + plural(count, 'setting') + '.')) savedForm = null;
        else e.preventDefault();
    });

    function loadConfig(view) {
        loading.show();
        ApiClient.getPluginConfiguration(PluginUniqueId).then(function (config) {
            view.querySelector('#EnableSettingsSync').checked = config.EnableSettingsSync;
            updateSyncStatus(view);
            view.querySelector('#SeerrEnabled').checked = config.SeerrEnabled;
            view.querySelector('#SeerrUrl').value = config.SeerrUrl || '';
            view.querySelector('#SeerrDisplayName').value = config.SeerrDisplayName || '';
            view.querySelector('#PublicServerUrl').value = config.PublicServerUrl || '';
            loadWebhookProvisioningStatus(view);
            view.querySelector('#CalendarAdminsOnly').value = config.CalendarAdminsOnly === true ? 'true' : 'false';
            view.querySelector('#CalendarDaysBack').value = config.CalendarDaysBack != null ? config.CalendarDaysBack : 14;
            view.querySelector('#CalendarDaysAhead').value = config.CalendarDaysAhead != null ? config.CalendarDaysAhead : 90;
            view.querySelector('#CalendarCacheMinutes').value = config.CalendarCacheMinutes != null ? config.CalendarCacheMinutes : 5;
            view.querySelector('#ArrInclude4kServers').value = config.ArrInclude4kServers === false ? 'false' : 'true';
            view.querySelector('#StuckDownloadNotify').checked = config.StuckDownloadNotify === true;
            view.querySelector('#StuckDownloadStalledHours').value = config.StuckDownloadStalledHours != null ? config.StuckDownloadStalledHours : 6;
            view.querySelector('#MdblistApiKey').value = config.MdblistApiKey || '';
            view.querySelector('#MdblistOfficialListsEnabled').checked = config.MdblistOfficialListsEnabled !== false;
            view.querySelector('#MdblistOfficialListsMaxItems').value = config.MdblistOfficialListsMaxItems || 250;
            view.querySelector('#TmdbApiKey').value = config.TmdbApiKey || '';
            view.querySelector('#RecommendationsProviderEnabled').checked = config.RecommendationsProviderEnabled !== false;
            view.querySelector('#StudioLogosEnabled').checked = config.StudioLogosEnabled !== false;
            view.querySelector('#StudioLogosMaxAgeDays').value = config.StudioLogosMaxAgeDays || 30;
            view.querySelector('#LeavingSoonEnabled').checked = config.LeavingSoonEnabled === true;
            view.querySelector('#LeavingSoonInactiveDays').value = config.LeavingSoonInactiveDays != null ? config.LeavingSoonInactiveDays : 90;
            view.querySelector('#LeavingSoonGraceDays').value = config.LeavingSoonGraceDays != null ? config.LeavingSoonGraceDays : 14;
            view.querySelector('#LeavingSoonKeepAdminsOnly').checked = config.LeavingSoonKeepAdminsOnly === true;
            loadLibraryPicker(view, '#LeavingSoonLibraryPicker', 'leavingSoonLibraryCb', config.LeavingSoonLibraryIds || [], ['movies', 'tvshows', 'mixed']);
            view.querySelector('#LeavingSoonRequestsEnabled').checked = config.LeavingSoonRequestsEnabled === true;
            view.querySelector('#LeavingSoonDeleteEnabled').checked = config.LeavingSoonDeleteEnabled === true;
            view.querySelector('#LeavingSoonDeleteDryRun').checked = config.LeavingSoonDeleteDryRun !== false;
            view.querySelector('#LeavingSoonRequestFilter').onchange = function () { loadLeavingSoonRequests(view); };
            view.querySelector('#LeavingSoonRequestsRefresh').onclick = function () { loadLeavingSoonRequests(view); };
            loadLeavingSoonRequests(view);
            view.querySelector('#AnimeMarkersEnabled').checked = config.AnimeMarkersEnabled === true;
            view.querySelector('#AnimeMarkerRecapLookup').checked = config.AnimeMarkerRecapLookup !== false;
            view.querySelector('#AnimeAudioMarkersEnabled').checked = config.AnimeAudioMarkersEnabled === true;
            view.querySelector('#AnimeAudioMarkersMovies').checked = config.AnimeAudioMarkersMovies === true;
            view.querySelector('#AnimeAudioSeparateDualAudio').checked = config.AnimeAudioSeparateDualAudio === true;
            view.querySelector('#AnimeAudioTrustSelectedLibraries').checked = config.AnimeAudioTrustSelectedLibraries === true;
            view.querySelector('#AnimeMarkerPlacement').value = config.AnimeMarkerPlacement || 'below';
            view.querySelector('#AnimeAudioLabelStyle').value = config.AnimeAudioLabelStyle || 'full';
            view.querySelector('#AnimeMarkerShowFiller').checked = config.AnimeMarkerShowFiller !== false;
            view.querySelector('#AnimeMarkerShowMixed').checked = config.AnimeMarkerShowMixed !== false;
            view.querySelector('#AnimeMarkerShowRecap').checked = config.AnimeMarkerShowRecap !== false;
            view.querySelector('#AnimeMarkerShowMangaCanon').checked = config.AnimeMarkerShowMangaCanon === true;
            view.querySelector('#AnimeMarkerShowAnimeCanon').checked = config.AnimeMarkerShowAnimeCanon === true;
            view.querySelector('#AnimeMarkerMaxAgeDays').value = config.AnimeMarkerMaxAgeDays || 30;
            view.querySelector('#AnimeMarkerVerboseLogging').checked = config.AnimeMarkerVerboseLogging === true;
            loadLibraryPicker(view, '#AnimeMarkerLibraryPicker', 'animeMarkerLibraryCb', config.AnimeMarkerLibraryIds || []);
            setPosterBadgeRules(view, config.PosterBadgeRules, config.PosterBadgeDefaults);
            view.querySelector('#FcmServiceAccountJson').value = config.FcmServiceAccountJson || '';
            view.querySelector('#FcmServiceAccountPath').value = config.FcmServiceAccountPath || '';
            view.querySelector('#PushRelayEnabled').checked = config.PushRelayEnabled !== false;
            view.querySelector('#PushRelayUrl').value = config.PushRelayUrl || '';
            view.querySelector('#PushRelayAppKey').value = config.PushRelayAppKey || '';
            setNullableBoolSelect(view, '#DefaultNotifyOnNewMedia', config.DefaultNotifyOnNewMedia);
            setNullableBoolSelect(view, '#DefaultNotifyOnRecordings', config.DefaultNotifyOnRecordings);
            setNullableBoolSelect(view, '#DefaultNotifyOnLibraryAdded', config.DefaultNotifyOnLibraryAdded);
            setNullableBoolSelect(view, '#DefaultNotifyOnNewRequests', config.DefaultNotifyOnNewRequests);
            setNullableBoolSelect(view, '#DefaultNotifyOnIssues', config.DefaultNotifyOnIssues);
            view.querySelector('#DefaultNewMediaScope').value = config.DefaultNewMediaScope || '';
            loadNotificationTemplates(view, config.NotificationTemplates || []);
            view.querySelector('#WebDefaultServerUrl').value = config.WebDefaultServerUrl || '';
            view.querySelector('#WebForcedServerUrl').value = config.WebForcedServerUrl || '';
            view.querySelector('#WebEnableWebRtcScan').checked = config.WebEnableWebRtcScan !== false;
            view.querySelector('#EnableClientLogUpload').checked = config.EnableClientLogUpload !== false;
            view.querySelector('#LiveTvDetectIncompleteRecordings').checked = config.LiveTvDetectIncompleteRecordings !== false;
            view.querySelector('#LiveTvRecordingOwners').checked = config.LiveTvRecordingOwners !== false;
            view.querySelector('#SmartSearchEnabled').checked = config.SmartSearchEnabled === true;
            view.querySelector('#SmartSearchModel').value = config.SmartSearchModel || 'english';
            view.querySelector('#SmartSearchEpisodes').checked = config.SmartSearchEpisodes === true;
            view.querySelector('#WatchPartiesEnabled').checked = config.WatchPartiesEnabled !== false;
            view.querySelector('#WatchPartyEveryoneControl').checked = config.WatchPartyEveryoneControl !== false;
            view.querySelector('#WatchPartyChat').checked = config.WatchPartyChat !== false;
            view.querySelector('#WatchPartyReactions').checked = config.WatchPartyReactions !== false;
            view.querySelector('#WatchPartyAlerts').checked = config.WatchPartyAlerts !== false;
            view.querySelector('#WatchPartyMaxMembers').value = config.WatchPartyMaxMembers || 20;
            view.querySelector('#LiveTvAutoRecordCompleteShowing').checked = config.LiveTvAutoRecordCompleteShowing === true;
            view.querySelector('#LiveTvIncompleteThresholdPercent').value = config.LiveTvIncompleteThresholdPercent || 90;
            view.querySelector('#LiveTvDeleteIncompleteCopies').checked = config.LiveTvDeleteIncompleteCopies === true;

            loadLibraryPicker(view, '#DefaultHiddenLibraryPicker', 'defaultHiddenLibraryCb', config.DefaultHiddenLibraryIds || []);
            loadLibraryPicker(view, '#DefaultHiddenFromLatestLibraryPicker', 'defaultHiddenFromLatestLibraryCb', config.DefaultHiddenFromLatestLibraryIds || []);

            view.querySelector('#GamesEnabled').checked = config.GamesEnabled === true;
            view.querySelector('#GamesIsolateWebApp').checked = config.GamesIsolateWebApp === true;
            loadGameLibraryPicker(view, config.GameLibraryIds || []);
            initGameCores(view, view.__moonfinState);
            view.querySelector('#GamesRommUrl').value = config.GamesRommUrl || '';
            view.querySelector('#GamesRommToken').value = config.GamesRommToken || '';
            loadRommLibraryPicker(view, config.GamesRommLibraryId || '');

            var deviceDefaults = camelKeysDeep(config.DefaultDeviceSettings) || {};
            DEFAULTS_PROFILE_NAMES.forEach(function (name) {
                defaultsState.profiles[name] = (name === 'global' ? camelKeysDeep(config.DefaultUserSettings) : deviceDefaults[name]) || {};
            });
            defaultsState.active = 'global';
            defaultsState.user = null;
            defaultsState.userRequest++;
            view.querySelector('#DefaultsUser').value = '';
            showDefaultsUserNote(view, '', true);
            fillUploadedThemes(view, config.UploadedThemes);
            populateDefaults(view, defaultsState.profiles.global);
            refreshDefaultsActions(view);

            savedForm = readForm(view, config);
            refreshUnsaved(view);
            loading.hide();
        }).catch(reportConfigError);
    }

    // Fills the User defaults form from one profile's defaults. The same form edits every
    // profile, so switching profiles reads the form back first and refills it.
    function populateDefaults(view, defaults) {
        defaultsState.generation++;
        setSelectValue(view, '#DefaultInterfaceStyle', defaults.interfaceStyle, 'Configured style');
        setSelectValue(view, '#DefaultVisualTheme', themeSelectValue(defaults), 'Configured theme');
        setSelectValue(view, '#DefaultDetailScreenStyle', defaults.detailScreenStyle, 'Configured style');
        setSelectValue(view, '#DefaultDetailOriginalTitleMode', defaults.detailOriginalTitleMode, 'Configured mode');
        setSelectValue(view, '#DefaultLibraryOriginalTitleMode', defaults.libraryOriginalTitleMode, 'Configured mode');
        setSelectValue(view, '#DefaultDetailButtonsMaxVisible', defaults.detailButtonsMaxVisible != null ? String(defaults.detailButtonsMaxVisible) : '', 'Configured count');
        setNullableBoolSelect(view, '#DefaultDetailExpandedTabs', defaults.detailExpandedTabs);
        setNullableBoolSelect(view, '#DefaultDetailShowTechnicalDetails', defaults.detailShowTechnicalDetails);
        setNullableBoolSelect(view, '#DefaultDetailShowFullDate', defaults.detailShowFullDate);
        setSelectValue(view, '#DefaultRecommendationSystemSource', defaults.recommendationSystemSource, 'Configured source');
        setNullableBoolSelect(view, '#DefaultRecommendationsApplyParentalRatingCap', defaults.recommendationsApplyParentalRatingCap);
        // One picker stands in for all three form factors.
        loadButtonPicker(view, '#DefaultDetailMetadataList', DETAIL_METADATA,
            defaults.detailMetadataOrderTv || defaults.detailMetadataOrderMobile || defaults.detailMetadataOrderDesktop || null,
            defaults.hiddenDetailMetadataTv || defaults.hiddenDetailMetadataMobile || defaults.hiddenDetailMetadataDesktop || null);
        loadButtonPicker(view, '#DefaultDetailButtonsList', DETAIL_BUTTONS,
            defaults.detailButtonOrderTv || defaults.detailButtonOrderMobile || defaults.detailButtonOrderDesktop || null,
            defaults.hiddenDetailButtonsTv || defaults.hiddenDetailButtonsMobile || defaults.hiddenDetailButtonsDesktop || null);
        loadButtonPicker(view, '#DefaultDetailSectionsList', DETAIL_SECTIONS, null,
            defaults.hiddenDetailSectionsTv || defaults.hiddenDetailSectionsMobile || defaults.hiddenDetailSectionsDesktop || null,
            true);
        setSelectValue(view, '#DefaultFocusColor', defaults.focusColor, 'Configured color');
        setSelectValue(view, '#DefaultClockBehavior', defaults.clockBehavior, 'Configured clock');
        setNullableBoolSelect(view, '#DefaultUse24HourClock', defaults.use24HourClock);
        setSelectValue(view, '#DefaultDesktopUiScale', defaults.desktopUiScale, 'Configured scale');
        setSelectValue(view, '#DefaultHomeBackdropStyle', homeBackdropStyleOf(defaults), 'Configured style');
        setNullableBoolSelect(view, '#DefaultDetailsBackdropEnabled', defaults.detailsBackdropEnabled);
        setNullableBoolSelect(view, '#DefaultDetailsBackdropShuffle', defaults.detailsBackdropShuffle);
        setSelectValue(view, '#DefaultDetailsBackdropIntervalMs', defaults.detailsBackdropIntervalMs, 'Configured duration');
        setSelectValue(view, '#DefaultDetailsBackdropSize', defaults.detailsBackdropSize, 'Configured size');
        setNullableBoolSelect(view, '#DefaultShowBookDiscoverTab', defaults.showBookDiscoverTab);
        setNullableBoolSelect(view, '#DefaultBookFoldersAsSeries', defaults.bookFoldersAsSeries);
        bindNullableRangeInput(view, '#DefaultBrowsingBlur');
        setNullableRangeInput(view, '#DefaultBrowsingBlur', defaults.browsingBlur);
        bindNullableRangeInput(view, '#DefaultDetailsScreenBlur');
        setNullableRangeInput(view, '#DefaultDetailsScreenBlur', defaults.detailsScreenBlur);
        setNullableBoolSelect(view, '#DefaultThemeMusicEnabled', defaults.themeMusicEnabled);
        setNullableBoolSelect(view, '#DefaultThemeMusicOnHomeRows', defaults.themeMusicOnHomeRows);
        setNullableBoolSelect(view, '#DefaultThemeMusicLoop', defaults.themeMusicLoop);
        bindNullableRangeInput(view, '#DefaultThemeMusicVolume', '%');
        setNullableRangeInput(view, '#DefaultThemeMusicVolume', defaults.themeMusicVolume, '%');
        setSelectValue(view, '#DefaultWatchedIndicator', defaults.watchedIndicator, 'Configured mode');
        setNullableBoolSelect(view, '#DefaultShowPosterLabels', defaults.showPosterLabels);
        setNullableBoolSelect(view, '#DefaultCardFocusExpansion', defaults.cardFocusExpansion);
        setSelectValue(view, '#DefaultScreensaverMode', defaults.screensaverMode, 'Configured mode');
        setSelectValue(view, '#DefaultScreensaverBackdrop', defaults.screensaverBackdrop, 'Configured backdrop');
        setSelectValue(view, '#DefaultScreensaverComponent', defaults.screensaverComponent, 'Configured component');
        setSelectValue(view, '#DefaultScreensaverMovement', defaults.screensaverMovement, 'Configured movement');
        setSelectValue(view, '#DefaultScreensaverPosition', defaults.screensaverPosition, 'Configured position');
        setSelectValue(view, '#DefaultScreensaverSize', defaults.screensaverSize, 'Configured size');
        setSelectValue(view, '#DefaultScreensaverContentType', defaults.screensaverContentType, 'Configured content type');
        loadMediaLibraryPicker(view, '#DefaultScreensaverLibraryPicker', 'screensaverLibraryCb', defaults.screensaverLibraryIds || []);
        loadScreensaverCollectionPicker(view, defaults.screensaverCollectionIds || []);
        loadScreensaverGenrePicker(view, defaults.screensaverExcludedGenres || []);
        setSelectValue(view, '#DefaultLoadingAnimationImage', defaults.loadingAnimationImage, 'Configured image');
        setSelectValue(view, '#DefaultLoadingAnimationPosition', defaults.loadingAnimationPosition, 'Configured position');
        setSelectValue(view, '#DefaultLoadingAnimationSize', defaults.loadingAnimationSize, 'Configured size');
        setSelectValue(view, '#DefaultLoadingAnimationSpeed', defaults.loadingAnimationSpeed, 'Configured speed');
        setNullableBoolSelect(view, '#DefaultShowLoadingAnimationText', defaults.showLoadingAnimationText);

        setSelectValue(view, '#DefaultNavbarPosition', defaults.navbarPosition, 'Configured position');
        setSelectValue(view, '#DefaultNavbarColor', defaults.navbarColor, 'Configured color');
        bindNullableRangeInput(view, '#DefaultNavbarOpacity', '%');
        setNullableRangeInput(view, '#DefaultNavbarOpacity', defaults.navbarOpacity, '%');
        setNullableBoolSelect(view, '#DefaultNavbarAlwaysExpanded', defaults.navbarAlwaysExpanded);
        setSelectValue(view, '#DefaultBottomNavbarStyle', defaults.bottomNavbarStyle, 'Configured style');
        setSelectValue(view, '#DefaultTopNavbarStyle', defaults.topNavbarStyle, 'Configured style');
        setSelectValue(view, '#DefaultSidebarStyle', defaults.sidebarStyle, 'Configured style');
        setBottomNavbarTabSelects(view, defaults.bottomNavbarTabs);
        setNullableBoolSelect(view, '#DefaultEnableFolderView', defaults.enableFolderView);
        setNullableBoolSelect(view, '#DefaultShowSeerrButton', defaults.showSeerrButton);
        setNullableBoolSelect(view, '#DefaultShowLiveTvButton', defaults.showLiveTvButton);
        setNullableBoolSelect(view, '#DefaultShowCalendarButton', defaults.showCalendarButton);
        setNullableBoolSelect(view, '#DefaultShowDownloadsButton', defaults.showDownloadsButton);
        setNullableBoolSelect(view, '#DefaultShowServerMessagesButton', defaults.showServerMessagesButton);

        // The library and collection sources from before are the random draw now.
        setSelectValue(view, '#DefaultMediaBarSourceType', ['library', 'collection'].indexOf(defaults.mediaBarSourceType) !== -1 ? 'random' : defaults.mediaBarSourceType, 'Configured source');
        loadAdminGenrePicker(view, defaults.mediaBarExcludedGenres || []);
        setSelectValue(view, '#DefaultMediaBarMode', defaults.mediaBarMode, 'Configured mode');
        setSelectValue(view, '#DefaultMediaBarContentType', defaults.mediaBarContentType, 'Configured content type');
        setSelectValue(view, '#DefaultMediaBarItemCount', defaults.mediaBarItemCount, 'Configured item count');
        setSelectValue(view, '#DefaultMediaBarSortOrder', defaults.mediaBarSortOrder, 'Configured sort order');
        setNullableBoolSelect(view, '#DefaultMediaBarAutoAdvance', defaults.mediaBarAutoAdvance);
        setSelectValue(view, '#DefaultMediaBarIntervalMs', defaults.mediaBarIntervalMs, 'Configured interval');
        setNullableBoolSelect(view, '#DefaultMediaBarRowPeek', defaults.mediaBarRowPeek);
        setNullableBoolSelect(view, '#DefaultMediaBarNewReleaseBanner', defaults.mediaBarNewReleaseBanner);
        setSelectValue(view, '#DefaultMediaBarNewReleaseDays', defaults.mediaBarNewReleaseDays, 'Configured window');
        setSelectValue(view, '#DefaultMediaBarNewReleaseKinds', defaults.mediaBarNewReleaseKinds, 'Configured labels');
        setSelectValue(view, '#DefaultMediaBarNewMovieDays', defaults.mediaBarNewMovieDays, 'Configured window');
        setNullableBoolSelect(view, '#DefaultMediaBarNewMovieDetail', defaults.mediaBarNewMovieDetail);
        setNullableBoolSelect(view, '#DefaultMediaBarFollowedFirst', defaults.mediaBarFollowedFirst);
        setNullableBoolSelect(view, '#DefaultMediaBarTrailerPreview', defaults.mediaBarTrailerPreview);
        setNullableBoolSelect(view, '#DefaultMediaBarTrailerAudio', defaults.mediaBarTrailerAudio);
        bindNullableRangeInput(view, '#DefaultTrailerVolume', '%');
        setNullableRangeInput(view, '#DefaultTrailerVolume', defaults.trailerVolume, '%');
        setNullableBoolSelect(view, '#DefaultMediaBarTrailerCaptions', defaults.mediaBarTrailerCaptions);
        setSelectValue(view, '#DefaultMediaPreviewMode', mediaPreviewModeOf(defaults), 'Configured preview');
        setNullableBoolSelect(view, '#DefaultPreviewAudioEnabled', defaults.previewAudioEnabled);
        bindNullableRangeInput(view, '#DefaultPreviewVolume', '%');
        setNullableRangeInput(view, '#DefaultPreviewVolume', defaults.previewVolume, '%');
        setSelectValue(view, '#DefaultSeasonalSurprise', defaults.seasonalSurprise, 'Configured surprise');
        setSelectValue(view, '#DefaultSeasonalDensity', defaults.seasonalDensity, 'Configured density');
        setNullableBoolSelect(view, '#DefaultSeasonalFollower', defaults.seasonalFollower);
        setSelectValue(view, '#DefaultSeasonalRowCountry', defaults.seasonalRowCountry, 'Configured country');
        renderSeasonalHolidayChecks(view, defaults.seasonalRowHiddenHolidays);
        setNullableBoolSelect(view, '#DefaultSeasonalRowAllYear', defaults.seasonalRowAllYear);

        setSelectValue(view, '#DefaultResumeSubtractDuration', defaults.resumeSubtractDuration != null ? String(defaults.resumeSubtractDuration) : '', 'Configured rewind');
        setSelectValue(view, '#DefaultUnpauseRewindDuration', defaults.unpauseRewindDuration != null ? String(defaults.unpauseRewindDuration) : '', 'Configured rewind');
        setSelectValue(view, '#DefaultSkipBackLength', defaults.skipBackLength != null ? String(defaults.skipBackLength) : '', 'Configured skip');
        setSelectValue(view, '#DefaultSkipForwardLength', defaults.skipForwardLength != null ? String(defaults.skipForwardLength) : '', 'Configured skip');
        setSelectValue(view, '#DefaultControlsHideDelay', defaults.controlsHideDelay != null ? String(defaults.controlsHideDelay) : '', 'Configured delay');
        setSelectValue(view, '#DefaultHdrControlsDimming', defaults.hdrControlsDimming != null ? String(defaults.hdrControlsDimming) : '', 'Configured dimming');

        fillLanguageSelect(view, '#DefaultDefaultAudioLanguage', false, true);
        fillLanguageSelect(view, '#DefaultDefaultSubtitleLanguage');
        fillLanguageSelect(view, '#DefaultFallbackAudioLanguage', true);
        fillLanguageSelect(view, '#DefaultFallbackSubtitleLanguage', true);
        setSelectValue(view, '#DefaultDefaultAudioLanguage', defaults.defaultAudioLanguage, 'Configured language');
        setSelectValue(view, '#DefaultFallbackAudioLanguage', defaults.fallbackAudioLanguage, 'Configured language');
        setNullableBoolSelect(view, '#DefaultPreferDefaultAudioTrack', defaults.preferDefaultAudioTrack);
        setNullableBoolSelect(view, '#DefaultPreferAudioDescription', defaults.preferAudioDescription);

        setSelectValue(view, '#DefaultSubtitleMode', defaults.subtitleMode, 'Configured mode');
        setSelectValue(view, '#DefaultDefaultSubtitleLanguage', defaults.defaultSubtitleLanguage, 'Configured language');
        setSelectValue(view, '#DefaultFallbackSubtitleLanguage', defaults.fallbackSubtitleLanguage, 'Configured language');
        setNullableBoolSelect(view, '#DefaultPreferSdhSubtitles', defaults.preferSdhSubtitles);
        setNullableBoolSelect(view, '#DefaultPreferTextSubtitles', defaults.preferTextSubtitles);
        setNullableBoolSelect(view, '#DefaultPreferExternalSubtitles', defaults.preferExternalSubtitles);
        setNullableBoolSelect(view, '#DefaultQuickSubtitleToggle', defaults.quickSubtitleToggle);
        setNullableBoolSelect(view, '#DefaultQuickSubtitleToggleToast', defaults.quickSubtitleToggleToast);

        setNullableBoolSelect(view, '#DefaultCinemaModeEnabled', defaults.cinemaModeEnabled);
        setNullableBoolSelect(view, '#DefaultCinemaModeSkipEnabled', defaults.cinemaModeSkipEnabled);
        setNullableBoolSelect(view, '#DefaultAutoplayNextEpisode', defaults.autoplayNextEpisode);
        setSelectValue(view, '#DefaultNextUpTimeout', defaults.nextUpTimeout != null ? String(defaults.nextUpTimeout) : '', 'Configured timeout');
        setSelectValue(view, '#DefaultStillWatchingBehavior', defaults.stillWatchingBehavior, 'Configured behavior');
        loadSegmentActions(view, defaults.mediaSegmentActions);
        setSelectValue(view, '#DefaultMediaSegmentCountdown', defaults.mediaSegmentCountdown, 'Configured countdown');
        setSelectValue(view, '#DefaultMediaSegmentAutoHide', defaults.mediaSegmentAutoHide, 'Configured timeout');
        setNullableBoolSelect(view, '#DefaultReplaceSkipOutroWithNextUp', defaults.replaceSkipOutroWithNextUp);
        setNullableBoolSelect(view, '#DefaultCinemaModeEpisodesEnabled', defaults.cinemaModeEpisodesEnabled);

        setSelectValue(view, '#DefaultHomeRowsStyle', defaults.homeRowsStyle, 'Configured style');
        setNullableBoolSelect(view, '#DefaultModernCardsOnMyMediaRow', defaults.modernCardsOnMyMediaRow);
        setNullableBoolSelect(view, '#DefaultFullScreenRows', defaults.fullScreenRows);
        setNullableBoolSelect(view, '#DefaultHomeRowInfoOverlay', defaults.homeRowInfoOverlay);
        bindNullableRangeInput(view, '#DefaultClassicHomeRowsPadding', 'px');
        setNullableRangeInput(view, '#DefaultClassicHomeRowsPadding', defaults.classicHomeRowsPadding, 'px');
        bindNullableRangeInput(view, '#DefaultModernHomeRowsPadding', 'px');
        setNullableRangeInput(view, '#DefaultModernHomeRowsPadding', defaults.modernHomeRowsPadding, 'px');
        setSelectValue(view, '#DefaultHomeImageTypeContinueWatching', defaults.homeImageTypeContinueWatching, 'Configured image type');
        loadHomeRowImageTypes(view, defaults.homeRowImageTypes);
        setSelectValue(view, '#DefaultPosterSize', defaults.posterSize, 'Configured size');
        setNullableBoolSelect(view, '#DefaultDisplayFavoritesRows', defaults.displayFavoritesRows);
        fillSortSelect(view, '#DefaultFavoritesRowSortBy', false);
        setSelectValue(view, '#DefaultFavoritesRowSortBy', defaults.favoritesRowSortBy, 'Configured sort');
        setNullableBoolSelect(view, '#DefaultDisplayCollectionsRows', defaults.displayCollectionsRows);
        fillSortSelect(view, '#DefaultCollectionsRowSortBy', true);
        setSelectValue(view, '#DefaultCollectionsRowSortBy', defaults.collectionsRowSortBy, 'Configured sort');
        setNullableBoolSelect(view, '#DefaultDisplayGenresRows', defaults.displayGenresRows);
        fillSortSelect(view, '#DefaultGenresRowSortBy', false);
        setSelectValue(view, '#DefaultGenresRowSortBy', defaults.genresRowSortBy, 'Configured sort');
        setNullableBoolSelect(view, '#DefaultDisplayPlaylistsRows', defaults.displayPlaylistsRows);
        fillSortSelect(view, '#DefaultPlaylistsRowSortBy', true);
        setSelectValue(view, '#DefaultPlaylistsRowSortBy', defaults.playlistsRowSortBy, 'Configured sort');
        setNullableBoolSelect(view, '#DefaultDisplayAudioRows', defaults.displayAudioRows);
        setSelectValue(view, '#DefaultAudioRowsSortBy', defaults.audioRowsSortBy, 'Configured sort');
        setNullableBoolSelect(view, '#DefaultHomeImageUseSeriesImage', defaults.homeImageUseSeriesImage);
        setNullableBoolSelect(view, '#DefaultDisplayRewatchRow', defaults.displayRewatchRow);
        setSelectValue(view, '#DefaultRewatchSortBy', defaults.rewatchSortBy, 'Configured sort');
        setNullableBoolSelect(view, '#DefaultDisplaySinceYouWatchedRows', defaults.displaySinceYouWatchedRows);
        loadHomeSectionsEditor(view, defaults.homeSections || null, defaults.homeRowOrder || null);
        setNullableBoolSelect(view, '#DefaultMergeContinueWatchingNextUp', defaults.mergeContinueWatchingNextUp);
        setSelectValue(view, '#DefaultContinueWatchingDefaultAction', defaults.continueWatchingDefaultAction, 'Configured default action');
        setSelectValue(view, '#DefaultNextUpMaxDays', defaults.nextUpMaxDays, 'Configured max days');

        setNullableBoolSelect(view, '#DefaultEnableMultiServerLibraries', defaults.enableMultiServerLibraries);
        setNullableBoolSelect(view, '#DefaultMergeLibrariesByType', defaults.mergeLibrariesByType);
        setNullableBoolSelect(view, '#DefaultHideWatchedInRecentRows', defaults.hideWatchedInRecentRows);
        setNullableBoolSelect(view, '#DefaultMergeRecentRowsByType', defaults.mergeRecentRowsByType);
        setSelectValue(view, '#DefaultRecentlyReleasedSeriesType', defaults.recentlyReleasedSeriesType, 'Configured sort');
        setNullableBoolSelect(view, '#DefaultGroupItemsIntoCollections', defaults.groupItemsIntoCollections);
        setNullableBoolSelect(view, '#DefaultShowMediaDetailsOnLibraryPage', defaults.showMediaDetailsOnLibraryPage);
        setNullableBoolSelect(view, '#DefaultLibraryCardTitles', defaults.libraryCardTitles);
        setNullableBoolSelect(view, '#DefaultUseDetailedSubHeadings', defaults.useDetailedSubHeadings);
        setNullableBoolSelect(view, '#DefaultHideBackdropsInLibraries', defaults.hideBackdropsInLibraries);
        setNullableBoolSelect(view, '#DefaultHideLibraryWatchProgress', defaults.hideLibraryWatchProgress);
        setNullableBoolSelect(view, '#DefaultHideLibraryUnwatchedCount', defaults.hideLibraryUnwatchedCount);

        setNullableBoolSelect(view, '#DefaultShowShuffleButton', defaults.showShuffleButton);
        setNullableBoolSelect(view, '#DefaultShowGenresButton', defaults.showGenresButton);
        setNullableBoolSelect(view, '#DefaultShowFavoritesButton', defaults.showFavoritesButton);
        setNullableBoolSelect(view, '#DefaultShowLibrariesInToolbar', defaults.showLibrariesInToolbar);
        setNullableBoolSelect(view, '#DefaultShowLibrariesIndividually', defaults.showLibrariesIndividually);
        setNullableBoolSelect(view, '#DefaultShowSyncPlayButton', defaults.showSyncPlayButton);
        setNullableBoolSelect(view, '#DefaultSyncPlayEnabled', defaults.syncPlayEnabled);
        setNullableBoolSelect(view, '#DefaultWatchPartyChatOverlay', defaults.watchPartyChatOverlay);
        setNullableBoolSelect(view, '#DefaultWatchPartyAlerts', defaults.watchPartyAlerts);

        setNullableBoolSelect(view, '#DefaultMdblistEnabled', defaults.mdblistEnabled);
        setNullableBoolSelect(view, '#DefaultTmdbEpisodeRatingsEnabled', defaults.tmdbEpisodeRatingsEnabled);
        setNullableBoolSelect(view, '#DefaultMdblistShowRatingBadges', defaults.mdblistShowRatingBadges);
        setNullableBoolSelect(view, '#DefaultMdblistShowRatingNames', defaults.mdblistShowRatingNames);
        loadRatingSourcesPicker(view, defaults.mdblistRatingSources || null);
        setNullableBoolSelect(view, '#DefaultHomeRowsMdblistEnabled', defaults.homeRowsMdblistEnabled);
        loadRatingSourcesPicker(view, defaults.homeRowsMdblistRatingSources || null, '#DefaultHomeRowsMdblistRatingSourcesList');
        setNullableBoolSelect(view, '#DefaultHomeRowsTmdbEpisodeRatingsEnabled', defaults.homeRowsTmdbEpisodeRatingsEnabled);
        setNullableBoolSelect(view, '#DefaultHomeRowsMdblistShowRatingNames', defaults.homeRowsMdblistShowRatingNames);
        setNullableBoolSelect(view, '#DefaultHomeRowsMdblistShowRatingBadges', defaults.homeRowsMdblistShowRatingBadges);
        setNullableBoolSelect(view, '#DefaultMediaBarMdblistEnabled', defaults.mediaBarMdblistEnabled);
        loadRatingSourcesPicker(view, defaults.mediaBarMdblistRatingSources || null, '#DefaultMediaBarMdblistRatingSourcesList');
        setNullableBoolSelect(view, '#DefaultMediaBarMdblistShowRatingNames', defaults.mediaBarMdblistShowRatingNames);
        setNullableBoolSelect(view, '#DefaultMediaBarMdblistShowRatingBadges', defaults.mediaBarMdblistShowRatingBadges);
        setNullableBoolSelect(view, '#DefaultSeerrShowMissingCollectionItems', defaults.seerrShowMissingCollectionItems);
        setNullableBoolSelect(view, '#DefaultShowSeerrAvailabilityBadges', defaults.showSeerrAvailabilityBadges);
        setSelectValue(view, '#DefaultSeerrBadgeStyle', defaults.seerrBadgeStyle, 'Configured style');
        fillSelect(view, '#DefaultSeerrRowsSortBy', EXTERNAL_ROW_SORT_OPTIONS);
        setSelectValue(view, '#DefaultSeerrRowsSortBy', defaults.seerrRowsSortBy, 'Configured sort');
        setSelectValue(view, '#DefaultSeerrRowsSortOrder', defaults.seerrRowsSortOrder, 'Configured direction');
        var seerrPicker = seerrRowsToPicker(defaults.seerrRows);
        loadSeerrDiscoveryPicker(view, seerrPicker.order, seerrPicker.hidden);
        setSelectValue(view, '#DefaultCalendarStyle', defaults.calendarStyle, 'Configured value');
        setSelectValue(view, '#DefaultCalendarWeekStart', defaults.calendarWeekStart, 'Configured value');
        setSelectValue(view, '#DefaultCalendarScope', defaults.calendarScope, 'Configured value');
        setNullableBoolSelect(view, '#DefaultCalendarShowEpisodes', defaults.calendarShowEpisodes);
        setNullableBoolSelect(view, '#DefaultCalendarShowMovies', defaults.calendarShowMovies);
        loadMediaLibraryPicker(view, '#DefaultCalendarLibraryPicker', 'calendarLibraryCb', defaults.calendarLibraryIds || []);
        setNullableBoolSelect(view, '#DefaultCalendarIncludeUnmonitored', defaults.calendarIncludeUnmonitored);
        setNullableBoolSelect(view, '#DefaultCalendarShowSpecials', defaults.calendarShowSpecials);
        setNullableBoolSelect(view, '#DefaultCalendarShowBadges', defaults.calendarShowBadges);
        setSelectValue(view, '#DefaultCalendarColorBy', defaults.calendarColorBy, 'Configured value');
        setSelectValue(view, '#DefaultCalendarImageType', defaults.calendarImageType, 'Configured value');
        setNullableBoolSelect(view, '#DefaultCalendarSpoilerSafe', defaults.calendarSpoilerSafe);
        setSelectValue(view, '#DefaultCalendarSelectAction', defaults.calendarSelectAction, 'Configured value');
        setNullableBoolSelect(view, '#DefaultCalendarRequestButton', defaults.calendarRequestButton);
        setNullableBoolSelect(view, '#DefaultCalendarReminders', defaults.calendarReminders);
        setNullableBoolSelect(view, '#DefaultCalendarRowSeeAll', defaults.calendarRowSeeAll);
        setNullableBoolSelect(view, '#DefaultShowNextAirDate', defaults.showNextAirDate);

        setNullableBoolSelect(view, '#DefaultConfirmExit', defaults.confirmExit);
        loadPlainDefaults(view, defaults);
        setSelectValue(view, '#DefaultKeyboardStyle', defaults.keyboardStyle, 'Configured style');
        setNullableBoolSelect(view, '#DefaultUpdateNotificationsEnabled', defaults.updateNotificationsEnabled);
        setNullableBoolSelect(view, '#DefaultHideDetailsMediaDescription', defaults.hideDetailsMediaDescription);
        setNullableBoolSelect(view, '#DefaultHideDetailsMediaDescriptionMovie', defaults.hideDetailsMediaDescriptionMovie);
        setNullableBoolSelect(view, '#DefaultHideDetailsMediaDescriptionShow', defaults.hideDetailsMediaDescriptionShow);
        setNullableBoolSelect(view, '#DefaultHideDetailsMediaDescriptionSeason', defaults.hideDetailsMediaDescriptionSeason);
        setNullableBoolSelect(view, '#DefaultHideDetailsMediaDescriptionEpisode', defaults.hideDetailsMediaDescriptionEpisode);
        setNullableBoolSelect(view, '#DefaultHideDetailsMediaDescriptionBoxSet', defaults.hideDetailsMediaDescriptionBoxSet);
        setNullableBoolSelect(view, '#DefaultMinimalistEpisodeDetails', defaults.minimalistEpisodeDetails);
        setNullableBoolSelect(view, '#DefaultDetailTrailersExternal', defaults.detailTrailersExternal);
        setNullableBoolSelect(view, '#DefaultDetailUseSeriesThumbnails', defaults.detailUseSeriesThumbnails);
        setNullableBoolSelect(view, '#DefaultPersonPageGroupItems', defaults.personPageGroupItems);
        setNullableBoolSelect(view, '#DefaultHomeRowsImageTypeOverride', defaults.homeRowsImageTypeOverride);
        setNullableBoolSelect(view, '#DefaultHideHomeMediaDescription', defaults.hideHomeMediaDescription);
        setNullableBoolSelect(view, '#DefaultHideHomeWatchProgress', defaults.hideHomeWatchProgress);
        setNullableBoolSelect(view, '#DefaultHideHomeUnwatchedCount', defaults.hideHomeUnwatchedCount);
        setNullableBoolSelect(view, '#DefaultCollectionsRowShowEpisodes', defaults.collectionsRowShowEpisodes);
        setNullableBoolSelect(view, '#DefaultPlaylistsRowShowEpisodes', defaults.playlistsRowShowEpisodes);
        setNullableBoolSelect(view, '#DefaultDisplayStudiosRows', defaults.displayStudiosRows);
        setNullableBoolSelect(view, '#DefaultRewatchIncludeMovies', defaults.rewatchIncludeMovies);
        setNullableBoolSelect(view, '#DefaultRewatchIncludeShows', defaults.rewatchIncludeShows);
        setNullableBoolSelect(view, '#DefaultRewatchIncludeCollections', defaults.rewatchIncludeCollections);
        setNullableBoolSelect(view, '#DefaultSinceYouWatchedIncludeWatched', defaults.sinceYouWatchedIncludeWatched);
        setNullableBoolSelect(view, '#DefaultSinceYouWatched1Enabled', defaults.sinceYouWatched1Enabled);
        setNullableBoolSelect(view, '#DefaultSinceYouWatched2Enabled', defaults.sinceYouWatched2Enabled);
        setNullableBoolSelect(view, '#DefaultSinceYouWatched3Enabled', defaults.sinceYouWatched3Enabled);
        setNullableBoolSelect(view, '#DefaultSinceYouWatched4Enabled', defaults.sinceYouWatched4Enabled);
        setNullableBoolSelect(view, '#DefaultSinceYouWatched5Enabled', defaults.sinceYouWatched5Enabled);
        setNullableBoolSelect(view, '#DefaultDisplayAudioLatest', defaults.displayAudioLatest);
        setNullableBoolSelect(view, '#DefaultDisplayAudioLastPlayed', defaults.displayAudioLastPlayed);
        setNullableBoolSelect(view, '#DefaultDisplayAudioFavorites', defaults.displayAudioFavorites);
        setNullableBoolSelect(view, '#DefaultDisplayAudioPlaylists', defaults.displayAudioPlaylists);
        setNullableBoolSelect(view, '#DefaultDisplayAudioAlbumArtists', defaults.displayAudioAlbumArtists);
        setNullableBoolSelect(view, '#DefaultDisplayAudioArtists', defaults.displayAudioArtists);
        setNullableBoolSelect(view, '#DefaultDisplayAudioAlbums', defaults.displayAudioAlbums);
        fillSelect(view, '#DefaultImdbRowsSortBy', EXTERNAL_ROW_SORT_OPTIONS);
        setSelectValue(view, '#DefaultImdbRowsSortBy', defaults.imdbRowsSortBy, 'Configured sort');
        setSelectValue(view, '#DefaultImdbRowsSortOrder', defaults.imdbRowsSortOrder, 'Configured direction');
        fillSelect(view, '#DefaultTmdbRowsSortBy', EXTERNAL_ROW_SORT_OPTIONS);
        setSelectValue(view, '#DefaultTmdbRowsSortBy', defaults.tmdbRowsSortBy, 'Configured sort');
        setSelectValue(view, '#DefaultTmdbRowsSortOrder', defaults.tmdbRowsSortOrder, 'Configured direction');
        setNullableBoolSelect(view, '#DefaultMergeRadarrSonarrCalendars', defaults.mergeRadarrSonarrCalendars);
        setNullableBoolSelect(view, '#DefaultRadarrCalendarShowCinema', defaults.radarrCalendarShowCinema);
        setNullableBoolSelect(view, '#DefaultRadarrCalendarShowDigital', defaults.radarrCalendarShowDigital);
        setNullableBoolSelect(view, '#DefaultRadarrCalendarShowPhysical', defaults.radarrCalendarShowPhysical);
        setNullableBoolSelect(view, '#DefaultRadarrCalendarShowDate', defaults.radarrCalendarShowDate);
        setNullableBoolSelect(view, '#DefaultSonarrCalendarShowDate', defaults.sonarrCalendarShowDate);
        setNullableBoolSelect(view, '#DefaultSonarrCalendarShowEpisodeInfo', defaults.sonarrCalendarShowEpisodeInfo);
        setNullableBoolSelect(view, '#DefaultRadarrCalendarHideDownloaded', defaults.radarrCalendarHideDownloaded);
        setNullableBoolSelect(view, '#DefaultSonarrCalendarHideDownloaded', defaults.sonarrCalendarHideDownloaded);
        setSelectValue(view, '#DefaultPersonalRatingStyle', defaults.personalRatingStyle, 'Configured style');
        setSelectValue(view, '#DefaultPersonalRatingIntervals', defaults.personalRatingIntervals == null ? null : String(defaults.personalRatingIntervals), 'Configured intervals');
        setSelectValue(view, '#DefaultPersonPageSortOption', defaults.personPageSortOption, 'Configured sort');
        setSelectValue(view, '#DefaultShuffleContentType', defaults.shuffleContentType, 'Configured content');
        setSelectValue(view, '#DefaultHomeRowsImageType', defaults.homeRowsImageType, 'Configured image type');
        setSelectValue(view, '#DefaultMediaTypeBadgeBehavior', defaults.mediaTypeBadgeBehavior, 'Configured behavior');
        setSelectValue(view, '#DefaultAudioRowsSortOrder', defaults.audioRowsSortOrder, 'Configured direction');
        setSelectValue(view, '#DefaultCollectionsRowSortOrder', defaults.collectionsRowSortOrder, 'Configured direction');
        setSelectValue(view, '#DefaultFavoritesRowSortOrder', defaults.favoritesRowSortOrder, 'Configured direction');
        setSelectValue(view, '#DefaultGenresRowSortOrder', defaults.genresRowSortOrder, 'Configured direction');
        setSelectValue(view, '#DefaultGenresRowItemFilter', defaults.genresRowItemFilter, 'Configured content');
        setSelectValue(view, '#DefaultPlaylistsRowSortOrder', defaults.playlistsRowSortOrder, 'Configured direction');
        fillSortSelect(view, '#DefaultStudiosRowSortBy', false);
        setSelectValue(view, '#DefaultStudiosRowSortBy', defaults.studiosRowSortBy, 'Configured sort');
        setSelectValue(view, '#DefaultStudiosRowSortOrder', defaults.studiosRowSortOrder, 'Configured direction');
        setSelectValue(view, '#DefaultSinceYouWatchedSource', defaults.sinceYouWatchedSource, 'Configured source');
        setSelectValue(view, '#DefaultSinceYouWatchedSourceType', defaults.sinceYouWatchedSourceType, 'Configured content');
        setSelectValue(view, '#DefaultSinceYouWatchedSourceItem', defaults.sinceYouWatchedSourceItem, 'Configured source');
        setSelectValue(view, '#DefaultLibraryStyle', defaults.libraryStyle, 'Configured style');
        setSelectValue(view, '#DefaultBookLibraryStyle', defaults.bookLibraryStyle, 'Configured style');
        setSelectValue(view, '#DefaultMusicLibraryStyle', defaults.musicLibraryStyle, 'Configured style');
        setSelectValue(view, '#DefaultLibraryPosterSize', defaults.libraryPosterSize, 'Configured size');
        setSelectValue(view, '#DefaultPlaylistPosterSize', defaults.playlistPosterSize, 'Configured size');
        setSelectValue(view, '#DefaultFavoritesViewStyle', defaults.favoritesViewStyle, 'Configured view');
        setSelectValue(view, '#DefaultAllGenresImageType', defaults.allGenresImageType, 'Configured image type');
        setSelectValue(view, '#DefaultAudioSortOption', defaults.audioSortOption, 'Configured sort');
        setSelectValue(view, '#DefaultLiveTvChannelSortBy', defaults.liveTvChannelSortBy, 'Configured sort');
        setSelectValue(view, '#DefaultEpgMobileView', defaults.epgMobileView, 'Configured view');
        setSelectValue(view, '#DefaultMediaBarOverlayColor', defaults.mediaBarOverlayColor, 'Configured color');
        bindNullableRangeInput(view, '#DefaultMediaBarOpacity', '%');
        setNullableRangeInput(view, '#DefaultMediaBarOpacity', defaults.mediaBarOpacity, '%');
        loadButtonPicker(view, '#DefaultOsdButtonsList', OSD_BUTTONS,
            defaults.osdButtonOrderTv || defaults.osdButtonOrderMobile || defaults.osdButtonOrderDesktop || null,
            defaults.hiddenOsdButtonsTv || defaults.hiddenOsdButtonsMobile || defaults.hiddenOsdButtonsDesktop || null);

        loadAdminLibraryPicker(view, defaults.mediaBarLibraryIds || []);
        loadAdminCollectionPicker(view, defaults.mediaBarCollectionIds || []);
        KIDS_PICKERS.forEach(function (p) { loadKidsPicker(view, p, defaults[p.key] || []); });
        loadKidsGrownUps(view, defaults.kidsModeGrownUps || []);
        applyFieldDependencies(view);
        afterDefaultsPopulated(view, defaults);
    }

    // A blank or broken number falls back, and 0 stays 0.
    function wholeNumberIn(raw, min, max, fallback) {
        var value = parseInt(raw, 10);
        return isNaN(value) ? fallback : Math.min(max, Math.max(min, value));
    }

    // Reads the page's settings. saved fills in for a picker nobody has touched. What comes back is a copy,
    // because the profiles in it keep changing as the admin edits.
    function readForm(view, saved) {
        var config = {};
        config.EnableSettingsSync = view.querySelector('#EnableSettingsSync').checked;
        config.SeerrEnabled = view.querySelector('#SeerrEnabled').checked;
        config.SeerrUrl = view.querySelector('#SeerrUrl').value || null;
        config.SeerrDisplayName = view.querySelector('#SeerrDisplayName').value || null;
        config.PublicServerUrl = view.querySelector('#PublicServerUrl').value || null;
        config.CalendarAdminsOnly = view.querySelector('#CalendarAdminsOnly').value === 'true';
        config.CalendarDaysBack = wholeNumberIn(view.querySelector('#CalendarDaysBack').value, 0, 365, 14);
        config.CalendarDaysAhead = wholeNumberIn(view.querySelector('#CalendarDaysAhead').value, 0, 730, 90);
        config.CalendarCacheMinutes = wholeNumberIn(view.querySelector('#CalendarCacheMinutes').value, 0, 1440, 5);
        config.ArrInclude4kServers = view.querySelector('#ArrInclude4kServers').value !== 'false';
        config.StuckDownloadNotify = view.querySelector('#StuckDownloadNotify').checked;
        config.StuckDownloadStalledHours = wholeNumberIn(view.querySelector('#StuckDownloadStalledHours').value, 1, 168, 6);
        config.MdblistApiKey = (view.querySelector('#MdblistApiKey').value || '').trim() || null;
        config.MdblistOfficialListsEnabled = view.querySelector('#MdblistOfficialListsEnabled').checked;
        config.MdblistOfficialListsMaxItems = parseInt(view.querySelector('#MdblistOfficialListsMaxItems').value, 10) || 250;
        config.TmdbApiKey = (view.querySelector('#TmdbApiKey').value || '').trim() || null;
        config.RecommendationsProviderEnabled = view.querySelector('#RecommendationsProviderEnabled').checked;
        config.StudioLogosEnabled = view.querySelector('#StudioLogosEnabled').checked;
        config.StudioLogosMaxAgeDays = parseInt(view.querySelector('#StudioLogosMaxAgeDays').value, 10) || 30;
        config.LeavingSoonEnabled = view.querySelector('#LeavingSoonEnabled').checked;
        config.LeavingSoonInactiveDays = wholeNumberIn(view.querySelector('#LeavingSoonInactiveDays').value, 1, 3650, 90);
        config.LeavingSoonGraceDays = wholeNumberIn(view.querySelector('#LeavingSoonGraceDays').value, 1, 365, 14);
        config.LeavingSoonKeepAdminsOnly = view.querySelector('#LeavingSoonKeepAdminsOnly').checked;
        config.LeavingSoonRequestsEnabled = view.querySelector('#LeavingSoonRequestsEnabled').checked;
        config.LeavingSoonDeleteEnabled = view.querySelector('#LeavingSoonDeleteEnabled').checked;
        config.LeavingSoonDeleteDryRun = view.querySelector('#LeavingSoonDeleteDryRun').checked;
        config.LeavingSoonLibraryIds = pickedIn(view, '#LeavingSoonLibraryPicker', saved.LeavingSoonLibraryIds);
        config.AnimeMarkersEnabled = view.querySelector('#AnimeMarkersEnabled').checked;
        config.AnimeMarkerRecapLookup = view.querySelector('#AnimeMarkerRecapLookup').checked;
        config.AnimeAudioMarkersEnabled = view.querySelector('#AnimeAudioMarkersEnabled').checked;
        config.AnimeAudioMarkersMovies = view.querySelector('#AnimeAudioMarkersMovies').checked;
        config.AnimeAudioSeparateDualAudio = view.querySelector('#AnimeAudioSeparateDualAudio').checked;
        config.AnimeAudioTrustSelectedLibraries = view.querySelector('#AnimeAudioTrustSelectedLibraries').checked;
        config.AnimeMarkerPlacement = view.querySelector('#AnimeMarkerPlacement').value || 'below';
        config.AnimeAudioLabelStyle = view.querySelector('#AnimeAudioLabelStyle').value || 'full';
        config.AnimeMarkerShowFiller = view.querySelector('#AnimeMarkerShowFiller').checked;
        config.AnimeMarkerShowMixed = view.querySelector('#AnimeMarkerShowMixed').checked;
        config.AnimeMarkerShowRecap = view.querySelector('#AnimeMarkerShowRecap').checked;
        config.AnimeMarkerShowMangaCanon = view.querySelector('#AnimeMarkerShowMangaCanon').checked;
        config.AnimeMarkerShowAnimeCanon = view.querySelector('#AnimeMarkerShowAnimeCanon').checked;
        config.AnimeMarkerMaxAgeDays = parseInt(view.querySelector('#AnimeMarkerMaxAgeDays').value, 10) || 30;
        config.AnimeMarkerVerboseLogging = view.querySelector('#AnimeMarkerVerboseLogging').checked;
        config.AnimeMarkerLibraryIds = pickedIn(view, '#AnimeMarkerLibraryPicker', saved.AnimeMarkerLibraryIds);
        config.PosterBadgeRules = getPosterBadgeRules();
        config.PosterBadgeDefaults = getPosterBadgeDefaults();
        config.FcmServiceAccountJson = view.querySelector('#FcmServiceAccountJson').value || null;
        config.FcmServiceAccountPath = view.querySelector('#FcmServiceAccountPath').value || null;
        config.PushRelayEnabled = view.querySelector('#PushRelayEnabled').checked;
        config.PushRelayUrl = (view.querySelector('#PushRelayUrl').value || '').trim()
            || 'https://push.moonfin.io/send';
        config.PushRelayAppKey = (view.querySelector('#PushRelayAppKey').value || '').trim() || null;
        config.DefaultNotifyOnNewMedia = getNullableBoolSelect(view, '#DefaultNotifyOnNewMedia');
        config.DefaultNotifyOnRecordings = getNullableBoolSelect(view, '#DefaultNotifyOnRecordings');
        config.DefaultNotifyOnLibraryAdded = getNullableBoolSelect(view, '#DefaultNotifyOnLibraryAdded');
        config.DefaultNotifyOnNewRequests = getNullableBoolSelect(view, '#DefaultNotifyOnNewRequests');
        config.DefaultNotifyOnIssues = getNullableBoolSelect(view, '#DefaultNotifyOnIssues');
        config.DefaultNewMediaScope = view.querySelector('#DefaultNewMediaScope').value || null;
        config.NotificationTemplates = readNotificationTemplates(view, saved.NotificationTemplates || []);
        config.WebDefaultServerUrl = view.querySelector('#WebDefaultServerUrl').value || null;
        config.WebForcedServerUrl = view.querySelector('#WebForcedServerUrl').value || null;
        config.WebEnableWebRtcScan = view.querySelector('#WebEnableWebRtcScan').checked;
        config.EnableClientLogUpload = view.querySelector('#EnableClientLogUpload').checked;
        config.LiveTvDetectIncompleteRecordings = view.querySelector('#LiveTvDetectIncompleteRecordings').checked;
        config.LiveTvRecordingOwners = view.querySelector('#LiveTvRecordingOwners').checked;
        config.SmartSearchEnabled = view.querySelector('#SmartSearchEnabled').checked;
        config.SmartSearchModel = view.querySelector('#SmartSearchModel').value || 'english';
        config.SmartSearchEpisodes = view.querySelector('#SmartSearchEpisodes').checked;
        config.WatchPartiesEnabled = view.querySelector('#WatchPartiesEnabled').checked;
        config.WatchPartyEveryoneControl = view.querySelector('#WatchPartyEveryoneControl').checked;
        config.WatchPartyChat = view.querySelector('#WatchPartyChat').checked;
        config.WatchPartyReactions = view.querySelector('#WatchPartyReactions').checked;
        config.WatchPartyAlerts = view.querySelector('#WatchPartyAlerts').checked;
        config.WatchPartyMaxMembers = wholeNumberIn(view.querySelector('#WatchPartyMaxMembers').value, 2, 100, 20);
        config.LiveTvAutoRecordCompleteShowing = view.querySelector('#LiveTvAutoRecordCompleteShowing').checked;
        config.LiveTvIncompleteThresholdPercent = Math.min(100, Math.max(50, parseInt(view.querySelector('#LiveTvIncompleteThresholdPercent').value, 10) || 90));
        config.LiveTvDeleteIncompleteCopies = view.querySelector('#LiveTvDeleteIncompleteCopies').checked;

        config.DefaultHiddenLibraryIds = pickedIn(view, '#DefaultHiddenLibraryPicker', saved.DefaultHiddenLibraryIds);
        config.DefaultHiddenFromLatestLibraryIds = pickedIn(view, '#DefaultHiddenFromLatestLibraryPicker', saved.DefaultHiddenFromLatestLibraryIds);

        config.GamesEnabled = view.querySelector('#GamesEnabled').checked;
        config.GamesIsolateWebApp = view.querySelector('#GamesIsolateWebApp').checked;
        config.GameLibraryIds = pickedIn(view, '#GameLibraryPicker', saved.GameLibraryIds);
        config.GamesRommUrl = view.querySelector('#GamesRommUrl').value.trim() || null;
        config.GamesRommToken = view.querySelector('#GamesRommToken').value.trim() || null;
        config.GamesRommLibraryId = view.querySelector('#GamesRommLibraryId').value || null;

        collectActiveDefaults(view);
        var defaults = adminDefaults();
        config.DefaultUserSettings = defaults.global;
        config.DefaultDeviceSettings = {};
        DEFAULTS_PROFILE_NAMES.slice(1).forEach(function (name) {
            var profile = defaults[name];
            // A built-in theme for a device has to clear an uploaded one set for all
            // devices, or the uploaded one would still win. Its reserved id does that,
            // for a pick saved before built-in picks wrote one.
            if (profile.visualTheme && !profile.customThemeId) {
                profile.customThemeId = BUILT_IN_THEME_IDS[profile.visualTheme]
                    || (defaults.global.customThemeId ? '' : null);
            }
            config.DefaultDeviceSettings[name] = isSetDefault(profile) ? profile : null;
        });
        return JSON.parse(JSON.stringify(config));
    }

    function saveConfig(view) {
        loading.show();
        return new Promise(function (resolve) {
            // Saving a form that never filled would blank every setting.
            if (!savedForm) {
                throw new Error('The settings never finished loading, so reload the page first.');
            }
            // Read right away, because the page may be gone by the time the server answers. Everything that
            // isn't on the form, like the messages, stays the way the server has it now.
            var form = readForm(view, savedForm);
            resolve(ApiClient.getPluginConfiguration(PluginUniqueId).then(function (config) {
                Object.assign(config, form);
                return ApiClient.updatePluginConfiguration(PluginUniqueId, config).then(function (result) {
                    savedForm = form;
                    refreshUnsaved(view);
                    Dashboard.processPluginConfigurationUpdateResult(result);
                });
            }));
        }).catch(function (error) {
            // Rethrown so runApplyDefaults, which chains on this, stops rather than
            // pushing defaults the save never persisted.
            reportConfigError(error);
            return Promise.reject(error);
        });
    }

    // Reads the User defaults form into d, the profile being edited.
    function collectDefaults(view, d) {
        function readPicker(key, selector) {
            var picked = pickedIn(view, selector, d[key]);
            d[key] = isSetDefault(picked) ? picked : null;
        }
        d.interfaceStyle = view.querySelector('#DefaultInterfaceStyle').value || null;
        var theme = view.querySelector('#DefaultVisualTheme').value;
        var uploadedTheme = theme.indexOf('custom:') === 0;
        d.visualTheme = uploadedTheme ? null : theme || null;
        d.customThemeId = uploadedTheme ? theme.slice(7) : BUILT_IN_THEME_IDS[theme] || null;
        d.detailScreenStyle = view.querySelector('#DefaultDetailScreenStyle').value || null;
        d.detailOriginalTitleMode = view.querySelector('#DefaultDetailOriginalTitleMode').value || null;
        d.libraryOriginalTitleMode = view.querySelector('#DefaultLibraryOriginalTitleMode').value || null;
        d.detailExpandedTabs = getNullableBoolSelect(view, '#DefaultDetailExpandedTabs');
        d.detailShowTechnicalDetails = getNullableBoolSelect(view, '#DefaultDetailShowTechnicalDetails');
        d.detailShowFullDate = getNullableBoolSelect(view, '#DefaultDetailShowFullDate');
        d.detailButtonsMaxVisible = getNullableIntInput(view, '#DefaultDetailButtonsMaxVisible');
        d.recommendationSystemSource = view.querySelector('#DefaultRecommendationSystemSource').value || null;
        d.recommendationsApplyParentalRatingCap = getNullableBoolSelect(view, '#DefaultRecommendationsApplyParentalRatingCap');
        collectFormFactorPicker(view, d, '#DefaultDetailMetadataList', 'detailMetadataOrder', 'hiddenDetailMetadata');
        collectFormFactorPicker(view, d, '#DefaultDetailButtonsList', 'detailButtonOrder', 'hiddenDetailButtons');
        collectFormFactorPicker(view, d, '#DefaultDetailSectionsList', null, 'hiddenDetailSections');
        d.focusColor = view.querySelector('#DefaultFocusColor').value || null;
        d.clockBehavior = view.querySelector('#DefaultClockBehavior').value || null;
        d.use24HourClock = getNullableBoolSelect(view, '#DefaultUse24HourClock');
        d.desktopUiScale = view.querySelector('#DefaultDesktopUiScale').value || null;
        var homeBackdropStyle = view.querySelector('#DefaultHomeBackdropStyle').value;
        // Phones and older apps only read the on and off switch, so it's written alongside the style.
        d.homeBackdropEnabled = homeBackdropStyle ? homeBackdropStyle !== 'off' : null;
        d.homeBackdropStyle = homeBackdropStyle || null;
        d.detailsBackdropEnabled = getNullableBoolSelect(view, '#DefaultDetailsBackdropEnabled');
        d.detailsBackdropShuffle = getNullableBoolSelect(view, '#DefaultDetailsBackdropShuffle');
        d.detailsBackdropIntervalMs = getNullableIntInput(view, '#DefaultDetailsBackdropIntervalMs');
        d.detailsBackdropSize = view.querySelector('#DefaultDetailsBackdropSize').value || null;
        d.showBookDiscoverTab = getNullableBoolSelect(view, '#DefaultShowBookDiscoverTab');
        d.bookFoldersAsSeries = getNullableBoolSelect(view, '#DefaultBookFoldersAsSeries');
        d.browsingBlur = getNullableRangeInputAsText(view, '#DefaultBrowsingBlur');
        d.detailsScreenBlur = getNullableRangeInputAsText(view, '#DefaultDetailsScreenBlur');
        d.themeMusicEnabled = getNullableBoolSelect(view, '#DefaultThemeMusicEnabled');
        d.themeMusicOnHomeRows = getNullableBoolSelect(view, '#DefaultThemeMusicOnHomeRows');
        d.themeMusicLoop = getNullableBoolSelect(view, '#DefaultThemeMusicLoop');
        d.themeMusicVolume = getNullableRangeInput(view, '#DefaultThemeMusicVolume');
        d.watchedIndicator = view.querySelector('#DefaultWatchedIndicator').value || null;
        d.showPosterLabels = getNullableBoolSelect(view, '#DefaultShowPosterLabels');
        d.cardFocusExpansion = getNullableBoolSelect(view, '#DefaultCardFocusExpansion');
        d.screensaverMode = view.querySelector('#DefaultScreensaverMode').value || null;
        d.screensaverBackdrop = view.querySelector('#DefaultScreensaverBackdrop').value || null;
        d.screensaverComponent = view.querySelector('#DefaultScreensaverComponent').value || null;
        d.screensaverMovement = view.querySelector('#DefaultScreensaverMovement').value || null;
        d.screensaverPosition = view.querySelector('#DefaultScreensaverPosition').value || null;
        d.screensaverSize = view.querySelector('#DefaultScreensaverSize').value || null;
        d.screensaverContentType = view.querySelector('#DefaultScreensaverContentType').value || null;
        readPicker('screensaverLibraryIds', '#DefaultScreensaverLibraryPicker');
        readPicker('screensaverCollectionIds', '#DefaultScreensaverCollectionPicker');
        readPicker('screensaverExcludedGenres', '#DefaultScreensaverGenrePicker');
        d.loadingAnimationImage = view.querySelector('#DefaultLoadingAnimationImage').value || null;
        d.loadingAnimationPosition = view.querySelector('#DefaultLoadingAnimationPosition').value || null;
        d.loadingAnimationSize = view.querySelector('#DefaultLoadingAnimationSize').value || null;
        d.loadingAnimationSpeed = view.querySelector('#DefaultLoadingAnimationSpeed').value || null;
        d.showLoadingAnimationText = getNullableBoolSelect(view, '#DefaultShowLoadingAnimationText');

        d.navbarPosition = view.querySelector('#DefaultNavbarPosition').value || null;
        d.navbarColor = view.querySelector('#DefaultNavbarColor').value || null;
        d.navbarOpacity = getNullableRangeInput(view, '#DefaultNavbarOpacity');
        d.navbarAlwaysExpanded = getNullableBoolSelect(view, '#DefaultNavbarAlwaysExpanded');
        d.bottomNavbarStyle = view.querySelector('#DefaultBottomNavbarStyle').value || null;
        d.topNavbarStyle = view.querySelector('#DefaultTopNavbarStyle').value || null;
        d.sidebarStyle = view.querySelector('#DefaultSidebarStyle').value || null;
        d.bottomNavbarTabs = getBottomNavbarTabSelects(view);
        d.enableFolderView = getNullableBoolSelect(view, '#DefaultEnableFolderView');
        d.showSeerrButton = getNullableBoolSelect(view, '#DefaultShowSeerrButton');
        d.showLiveTvButton = getNullableBoolSelect(view, '#DefaultShowLiveTvButton');
        d.showCalendarButton = getNullableBoolSelect(view, '#DefaultShowCalendarButton');
        d.showDownloadsButton = getNullableBoolSelect(view, '#DefaultShowDownloadsButton');
        d.showServerMessagesButton = getNullableBoolSelect(view, '#DefaultShowServerMessagesButton');

        d.mediaBarSourceType = view.querySelector('#DefaultMediaBarSourceType').value || null;
        readPicker('mediaBarExcludedGenres', '#DefaultGenrePicker');
        d.mediaBarMode = view.querySelector('#DefaultMediaBarMode').value || null;
        d.mediaBarContentType = view.querySelector('#DefaultMediaBarContentType').value || null;
        d.mediaBarItemCount = getNullableIntInput(view, '#DefaultMediaBarItemCount');
        d.mediaBarSortOrder = view.querySelector('#DefaultMediaBarSortOrder').value || null;
        d.mediaBarAutoAdvance = getNullableBoolSelect(view, '#DefaultMediaBarAutoAdvance');
        d.mediaBarIntervalMs = getNullableIntInput(view, '#DefaultMediaBarIntervalMs');
        d.mediaBarRowPeek = getNullableBoolSelect(view, '#DefaultMediaBarRowPeek');
        d.mediaBarNewReleaseBanner = getNullableBoolSelect(view, '#DefaultMediaBarNewReleaseBanner');
        d.mediaBarNewReleaseDays = getNullableIntInput(view, '#DefaultMediaBarNewReleaseDays');
        d.mediaBarNewReleaseKinds = view.querySelector('#DefaultMediaBarNewReleaseKinds').value || null;
        d.mediaBarNewMovieDays = getNullableIntInput(view, '#DefaultMediaBarNewMovieDays');
        d.mediaBarNewMovieDetail = getNullableBoolSelect(view, '#DefaultMediaBarNewMovieDetail');
        d.mediaBarFollowedFirst = getNullableBoolSelect(view, '#DefaultMediaBarFollowedFirst');
        d.mediaBarTrailerPreview = getNullableBoolSelect(view, '#DefaultMediaBarTrailerPreview');
        d.mediaBarTrailerAudio = getNullableBoolSelect(view, '#DefaultMediaBarTrailerAudio');
        d.trailerVolume = getNullableRangeInput(view, '#DefaultTrailerVolume');
        d.mediaBarTrailerCaptions = getNullableBoolSelect(view, '#DefaultMediaBarTrailerCaptions');
        var mediaPreviewMode = view.querySelector('#DefaultMediaPreviewMode').value;
        // Older apps only read the on and off switch, so it's written alongside the mode.
        d.episodePreviewEnabled = mediaPreviewMode ? mediaPreviewMode !== 'off' : null;
        d.mediaPreviewMode = mediaPreviewMode || null;
        d.previewAudioEnabled = getNullableBoolSelect(view, '#DefaultPreviewAudioEnabled');
        d.previewVolume = getNullableRangeInput(view, '#DefaultPreviewVolume');
        d.seasonalSurprise = view.querySelector('#DefaultSeasonalSurprise').value || null;
        d.seasonalDensity = view.querySelector('#DefaultSeasonalDensity').value || null;
        d.seasonalFollower = getNullableBoolSelect(view, '#DefaultSeasonalFollower');
        d.seasonalRowCountry = view.querySelector('#DefaultSeasonalRowCountry').value || null;
        d.seasonalRowHiddenHolidays = readSeasonalHiddenHolidays(view);
        d.seasonalRowAllYear = getNullableBoolSelect(view, '#DefaultSeasonalRowAllYear');

        // Clients store this one as text, unlike the millisecond fields below.
        d.resumeSubtractDuration = view.querySelector('#DefaultResumeSubtractDuration').value || null;
        d.unpauseRewindDuration = getNullableIntInput(view, '#DefaultUnpauseRewindDuration');
        d.skipBackLength = getNullableIntInput(view, '#DefaultSkipBackLength');
        d.skipForwardLength = getNullableIntInput(view, '#DefaultSkipForwardLength');
        d.controlsHideDelay = getNullableIntInput(view, '#DefaultControlsHideDelay');
        d.hdrControlsDimming = getNullableIntInput(view, '#DefaultHdrControlsDimming');

        d.defaultAudioLanguage = view.querySelector('#DefaultDefaultAudioLanguage').value.trim() || null;
        d.fallbackAudioLanguage = view.querySelector('#DefaultFallbackAudioLanguage').value.trim() || null;
        d.preferDefaultAudioTrack = getNullableBoolSelect(view, '#DefaultPreferDefaultAudioTrack');
        d.preferAudioDescription = getNullableBoolSelect(view, '#DefaultPreferAudioDescription');

        d.subtitleMode = view.querySelector('#DefaultSubtitleMode').value || null;
        d.defaultSubtitleLanguage = view.querySelector('#DefaultDefaultSubtitleLanguage').value.trim() || null;
        d.fallbackSubtitleLanguage = view.querySelector('#DefaultFallbackSubtitleLanguage').value.trim() || null;
        d.preferSdhSubtitles = getNullableBoolSelect(view, '#DefaultPreferSdhSubtitles');
        d.preferTextSubtitles = getNullableBoolSelect(view, '#DefaultPreferTextSubtitles');
        d.preferExternalSubtitles = getNullableBoolSelect(view, '#DefaultPreferExternalSubtitles');
        d.quickSubtitleToggle = getNullableBoolSelect(view, '#DefaultQuickSubtitleToggle');
        d.quickSubtitleToggleToast = getNullableBoolSelect(view, '#DefaultQuickSubtitleToggleToast');

        d.cinemaModeEnabled = getNullableBoolSelect(view, '#DefaultCinemaModeEnabled');
        d.cinemaModeSkipEnabled = getNullableBoolSelect(view, '#DefaultCinemaModeSkipEnabled');
        d.autoplayNextEpisode = getNullableBoolSelect(view, '#DefaultAutoplayNextEpisode');
        d.nextUpTimeout = getNullableIntInput(view, '#DefaultNextUpTimeout');
        d.stillWatchingBehavior = view.querySelector('#DefaultStillWatchingBehavior').value || null;
        d.mediaSegmentActions = getSegmentActionsValue(view);
        d.mediaSegmentCountdown = view.querySelector('#DefaultMediaSegmentCountdown').value || null;
        d.mediaSegmentAutoHide = view.querySelector('#DefaultMediaSegmentAutoHide').value || null;
        d.replaceSkipOutroWithNextUp = getNullableBoolSelect(view, '#DefaultReplaceSkipOutroWithNextUp');
        d.cinemaModeEpisodesEnabled = getNullableBoolSelect(view, '#DefaultCinemaModeEpisodesEnabled');

        if (view.querySelector('#DefaultKidsModeGrownUps').dataset.edited === 'true') {
            var grownUps = Array.prototype.filter.call(view.querySelectorAll('#DefaultKidsModeGrownUps .kidsGrownUpRow'), function (row) {
                return row.querySelector('.adminKidsGrownUpCb').checked;
            }).map(function (row) {
                return { userId: row.dataset.id, title: row.querySelector('.kidsGrownUpTitle').value.trim() || row.dataset.name };
            });
            d.kidsModeGrownUps = grownUps.length > 0 ? grownUps : null;
        }
        KIDS_PICKERS.forEach(function (p) { readPicker(p.key, '#' + p.id + 'Ids'); });
        readPicker('mediaBarCollectionIds', '#DefaultCollectionPicker');
        readPicker('mediaBarLibraryIds', '#DefaultLibraryPicker');

        d.homeRowsStyle = view.querySelector('#DefaultHomeRowsStyle').value || null;
        d.modernCardsOnMyMediaRow = getNullableBoolSelect(view, '#DefaultModernCardsOnMyMediaRow');
        d.fullScreenRows = getNullableBoolSelect(view, '#DefaultFullScreenRows');
        d.homeRowInfoOverlay = getNullableBoolSelect(view, '#DefaultHomeRowInfoOverlay');
        d.classicHomeRowsPadding = getNullableRangeInput(view, '#DefaultClassicHomeRowsPadding');
        d.modernHomeRowsPadding = getNullableRangeInput(view, '#DefaultModernHomeRowsPadding');
        d.posterSize = view.querySelector('#DefaultPosterSize').value || null;
        d.homeImageTypeContinueWatching = view.querySelector('#DefaultHomeImageTypeContinueWatching').value || null;
        d.homeRowImageTypes = getHomeRowImageTypesValue(view);
        d.displayFavoritesRows = getNullableBoolSelect(view, '#DefaultDisplayFavoritesRows');
        d.favoritesRowSortBy = view.querySelector('#DefaultFavoritesRowSortBy').value || null;
        d.displayCollectionsRows = getNullableBoolSelect(view, '#DefaultDisplayCollectionsRows');
        d.collectionsRowSortBy = view.querySelector('#DefaultCollectionsRowSortBy').value || null;
        d.displayGenresRows = getNullableBoolSelect(view, '#DefaultDisplayGenresRows');
        d.genresRowSortBy = view.querySelector('#DefaultGenresRowSortBy').value || null;
        d.displayPlaylistsRows = getNullableBoolSelect(view, '#DefaultDisplayPlaylistsRows');
        d.playlistsRowSortBy = view.querySelector('#DefaultPlaylistsRowSortBy').value || null;
        d.displayAudioRows = getNullableBoolSelect(view, '#DefaultDisplayAudioRows');
        d.audioRowsSortBy = view.querySelector('#DefaultAudioRowsSortBy').value || null;
        d.displayRewatchRow = getNullableBoolSelect(view, '#DefaultDisplayRewatchRow');
        d.rewatchSortBy = view.querySelector('#DefaultRewatchSortBy').value || null;
        d.displaySinceYouWatchedRows = getNullableBoolSelect(view, '#DefaultDisplaySinceYouWatchedRows');
        d.homeImageUseSeriesImage = getNullableBoolSelect(view, '#DefaultHomeImageUseSeriesImage');
        var homeSections = getHomeSectionsValue(view);
        d.homeSections = homeSections;
        d.homeRowOrder = getHomeRowOrderValue(view, homeSections);
        d.mergeContinueWatchingNextUp = getNullableBoolSelect(view, '#DefaultMergeContinueWatchingNextUp');
        d.continueWatchingDefaultAction = view.querySelector('#DefaultContinueWatchingDefaultAction').value || null;
        d.nextUpMaxDays = getNullableIntInput(view, '#DefaultNextUpMaxDays');

        d.enableMultiServerLibraries = getNullableBoolSelect(view, '#DefaultEnableMultiServerLibraries');
        d.mergeLibrariesByType = getNullableBoolSelect(view, '#DefaultMergeLibrariesByType');
        d.hideWatchedInRecentRows = getNullableBoolSelect(view, '#DefaultHideWatchedInRecentRows');
        d.mergeRecentRowsByType = getNullableBoolSelect(view, '#DefaultMergeRecentRowsByType');
        d.recentlyReleasedSeriesType = view.querySelector('#DefaultRecentlyReleasedSeriesType').value || null;
        d.groupItemsIntoCollections = getNullableBoolSelect(view, '#DefaultGroupItemsIntoCollections');
        d.showMediaDetailsOnLibraryPage = getNullableBoolSelect(view, '#DefaultShowMediaDetailsOnLibraryPage');
        d.libraryCardTitles = getNullableBoolSelect(view, '#DefaultLibraryCardTitles');
        d.useDetailedSubHeadings = getNullableBoolSelect(view, '#DefaultUseDetailedSubHeadings');
        d.hideBackdropsInLibraries = getNullableBoolSelect(view, '#DefaultHideBackdropsInLibraries');
        d.hideLibraryWatchProgress = getNullableBoolSelect(view, '#DefaultHideLibraryWatchProgress');
        d.hideLibraryUnwatchedCount = getNullableBoolSelect(view, '#DefaultHideLibraryUnwatchedCount');

        d.showShuffleButton = getNullableBoolSelect(view, '#DefaultShowShuffleButton');
        d.showGenresButton = getNullableBoolSelect(view, '#DefaultShowGenresButton');
        d.showFavoritesButton = getNullableBoolSelect(view, '#DefaultShowFavoritesButton');
        d.showLibrariesInToolbar = getNullableBoolSelect(view, '#DefaultShowLibrariesInToolbar');
        d.showLibrariesIndividually = getNullableBoolSelect(view, '#DefaultShowLibrariesIndividually');
        d.showSyncPlayButton = getNullableBoolSelect(view, '#DefaultShowSyncPlayButton');
        d.syncPlayEnabled = getNullableBoolSelect(view, '#DefaultSyncPlayEnabled');
        d.watchPartyChatOverlay = getNullableBoolSelect(view, '#DefaultWatchPartyChatOverlay');
        d.watchPartyAlerts = getNullableBoolSelect(view, '#DefaultWatchPartyAlerts');

        d.mdblistEnabled = getNullableBoolSelect(view, '#DefaultMdblistEnabled');
        d.tmdbEpisodeRatingsEnabled = getNullableBoolSelect(view, '#DefaultTmdbEpisodeRatingsEnabled');
        d.mdblistShowRatingBadges = getNullableBoolSelect(view, '#DefaultMdblistShowRatingBadges');
        d.mdblistShowRatingNames = getNullableBoolSelect(view, '#DefaultMdblistShowRatingNames');
        d.mdblistRatingSources = getRatingSourcesValue(view);
        d.homeRowsMdblistEnabled = getNullableBoolSelect(view, '#DefaultHomeRowsMdblistEnabled');
        d.homeRowsMdblistRatingSources = getRatingSourcesValue(view, '#DefaultHomeRowsMdblistRatingSourcesList');
        d.homeRowsTmdbEpisodeRatingsEnabled = getNullableBoolSelect(view, '#DefaultHomeRowsTmdbEpisodeRatingsEnabled');
        d.homeRowsMdblistShowRatingNames = getNullableBoolSelect(view, '#DefaultHomeRowsMdblistShowRatingNames');
        d.homeRowsMdblistShowRatingBadges = getNullableBoolSelect(view, '#DefaultHomeRowsMdblistShowRatingBadges');
        d.mediaBarMdblistEnabled = getNullableBoolSelect(view, '#DefaultMediaBarMdblistEnabled');
        d.mediaBarMdblistRatingSources = getRatingSourcesValue(view, '#DefaultMediaBarMdblistRatingSourcesList');
        d.mediaBarMdblistShowRatingNames = getNullableBoolSelect(view, '#DefaultMediaBarMdblistShowRatingNames');
        d.mediaBarMdblistShowRatingBadges = getNullableBoolSelect(view, '#DefaultMediaBarMdblistShowRatingBadges');
        d.seerrShowMissingCollectionItems = getNullableBoolSelect(view, '#DefaultSeerrShowMissingCollectionItems');
        d.showSeerrAvailabilityBadges = getNullableBoolSelect(view, '#DefaultShowSeerrAvailabilityBadges');
        d.seerrBadgeStyle = view.querySelector('#DefaultSeerrBadgeStyle').value || null;
        // seerrRows carries more than the ordering, so merge rather than replace.
        var seerrRows = Object.assign({}, d.seerrRows || {});
        seerrRows.rowOrder = getSeerrDiscoveryRowOrder(view);
        d.seerrRows = seerrRows;
        d.seerrRowsSortBy = view.querySelector('#DefaultSeerrRowsSortBy').value || null;
        d.seerrRowsSortOrder = view.querySelector('#DefaultSeerrRowsSortOrder').value || null;
        d.calendarStyle = view.querySelector('#DefaultCalendarStyle').value || null;
        d.calendarWeekStart = view.querySelector('#DefaultCalendarWeekStart').value || null;
        d.calendarScope = view.querySelector('#DefaultCalendarScope').value || null;
        d.calendarShowEpisodes = getNullableBoolSelect(view, '#DefaultCalendarShowEpisodes');
        d.calendarShowMovies = getNullableBoolSelect(view, '#DefaultCalendarShowMovies');
        readPicker('calendarLibraryIds', '#DefaultCalendarLibraryPicker');
        d.calendarIncludeUnmonitored = getNullableBoolSelect(view, '#DefaultCalendarIncludeUnmonitored');
        d.calendarShowSpecials = getNullableBoolSelect(view, '#DefaultCalendarShowSpecials');
        d.calendarShowBadges = getNullableBoolSelect(view, '#DefaultCalendarShowBadges');
        d.calendarColorBy = view.querySelector('#DefaultCalendarColorBy').value || null;
        d.calendarImageType = view.querySelector('#DefaultCalendarImageType').value || null;
        d.calendarSpoilerSafe = getNullableBoolSelect(view, '#DefaultCalendarSpoilerSafe');
        d.calendarSelectAction = view.querySelector('#DefaultCalendarSelectAction').value || null;
        d.calendarRequestButton = getNullableBoolSelect(view, '#DefaultCalendarRequestButton');
        d.calendarReminders = getNullableBoolSelect(view, '#DefaultCalendarReminders');
        d.calendarRowSeeAll = getNullableBoolSelect(view, '#DefaultCalendarRowSeeAll');
        d.showNextAirDate = getNullableBoolSelect(view, '#DefaultShowNextAirDate');

        d.confirmExit = getNullableBoolSelect(view, '#DefaultConfirmExit');
        collectPlainDefaults(view, d);
        d.keyboardStyle = view.querySelector('#DefaultKeyboardStyle').value || null;
        d.updateNotificationsEnabled = getNullableBoolSelect(view, '#DefaultUpdateNotificationsEnabled');
        d.hideDetailsMediaDescription = getNullableBoolSelect(view, '#DefaultHideDetailsMediaDescription');
        d.hideDetailsMediaDescriptionMovie = getNullableBoolSelect(view, '#DefaultHideDetailsMediaDescriptionMovie');
        d.hideDetailsMediaDescriptionShow = getNullableBoolSelect(view, '#DefaultHideDetailsMediaDescriptionShow');
        d.hideDetailsMediaDescriptionSeason = getNullableBoolSelect(view, '#DefaultHideDetailsMediaDescriptionSeason');
        d.hideDetailsMediaDescriptionEpisode = getNullableBoolSelect(view, '#DefaultHideDetailsMediaDescriptionEpisode');
        d.hideDetailsMediaDescriptionBoxSet = getNullableBoolSelect(view, '#DefaultHideDetailsMediaDescriptionBoxSet');
        d.minimalistEpisodeDetails = getNullableBoolSelect(view, '#DefaultMinimalistEpisodeDetails');
        d.detailTrailersExternal = getNullableBoolSelect(view, '#DefaultDetailTrailersExternal');
        d.detailUseSeriesThumbnails = getNullableBoolSelect(view, '#DefaultDetailUseSeriesThumbnails');
        d.personPageGroupItems = getNullableBoolSelect(view, '#DefaultPersonPageGroupItems');
        d.homeRowsImageTypeOverride = getNullableBoolSelect(view, '#DefaultHomeRowsImageTypeOverride');
        d.hideHomeMediaDescription = getNullableBoolSelect(view, '#DefaultHideHomeMediaDescription');
        d.hideHomeWatchProgress = getNullableBoolSelect(view, '#DefaultHideHomeWatchProgress');
        d.hideHomeUnwatchedCount = getNullableBoolSelect(view, '#DefaultHideHomeUnwatchedCount');
        d.collectionsRowShowEpisodes = getNullableBoolSelect(view, '#DefaultCollectionsRowShowEpisodes');
        d.playlistsRowShowEpisodes = getNullableBoolSelect(view, '#DefaultPlaylistsRowShowEpisodes');
        d.displayStudiosRows = getNullableBoolSelect(view, '#DefaultDisplayStudiosRows');
        d.rewatchIncludeMovies = getNullableBoolSelect(view, '#DefaultRewatchIncludeMovies');
        d.rewatchIncludeShows = getNullableBoolSelect(view, '#DefaultRewatchIncludeShows');
        d.rewatchIncludeCollections = getNullableBoolSelect(view, '#DefaultRewatchIncludeCollections');
        d.sinceYouWatchedIncludeWatched = getNullableBoolSelect(view, '#DefaultSinceYouWatchedIncludeWatched');
        d.sinceYouWatched1Enabled = getNullableBoolSelect(view, '#DefaultSinceYouWatched1Enabled');
        d.sinceYouWatched2Enabled = getNullableBoolSelect(view, '#DefaultSinceYouWatched2Enabled');
        d.sinceYouWatched3Enabled = getNullableBoolSelect(view, '#DefaultSinceYouWatched3Enabled');
        d.sinceYouWatched4Enabled = getNullableBoolSelect(view, '#DefaultSinceYouWatched4Enabled');
        d.sinceYouWatched5Enabled = getNullableBoolSelect(view, '#DefaultSinceYouWatched5Enabled');
        d.displayAudioLatest = getNullableBoolSelect(view, '#DefaultDisplayAudioLatest');
        d.displayAudioLastPlayed = getNullableBoolSelect(view, '#DefaultDisplayAudioLastPlayed');
        d.displayAudioFavorites = getNullableBoolSelect(view, '#DefaultDisplayAudioFavorites');
        d.displayAudioPlaylists = getNullableBoolSelect(view, '#DefaultDisplayAudioPlaylists');
        d.displayAudioAlbumArtists = getNullableBoolSelect(view, '#DefaultDisplayAudioAlbumArtists');
        d.displayAudioArtists = getNullableBoolSelect(view, '#DefaultDisplayAudioArtists');
        d.displayAudioAlbums = getNullableBoolSelect(view, '#DefaultDisplayAudioAlbums');
        d.imdbRowsSortBy = view.querySelector('#DefaultImdbRowsSortBy').value || null;
        d.imdbRowsSortOrder = view.querySelector('#DefaultImdbRowsSortOrder').value || null;
        d.tmdbRowsSortBy = view.querySelector('#DefaultTmdbRowsSortBy').value || null;
        d.tmdbRowsSortOrder = view.querySelector('#DefaultTmdbRowsSortOrder').value || null;
        d.mergeRadarrSonarrCalendars = getNullableBoolSelect(view, '#DefaultMergeRadarrSonarrCalendars');
        d.radarrCalendarShowCinema = getNullableBoolSelect(view, '#DefaultRadarrCalendarShowCinema');
        d.radarrCalendarShowDigital = getNullableBoolSelect(view, '#DefaultRadarrCalendarShowDigital');
        d.radarrCalendarShowPhysical = getNullableBoolSelect(view, '#DefaultRadarrCalendarShowPhysical');
        d.radarrCalendarShowDate = getNullableBoolSelect(view, '#DefaultRadarrCalendarShowDate');
        d.sonarrCalendarShowDate = getNullableBoolSelect(view, '#DefaultSonarrCalendarShowDate');
        d.sonarrCalendarShowEpisodeInfo = getNullableBoolSelect(view, '#DefaultSonarrCalendarShowEpisodeInfo');
        d.radarrCalendarHideDownloaded = getNullableBoolSelect(view, '#DefaultRadarrCalendarHideDownloaded');
        d.sonarrCalendarHideDownloaded = getNullableBoolSelect(view, '#DefaultSonarrCalendarHideDownloaded');
        d.personalRatingStyle = view.querySelector('#DefaultPersonalRatingStyle').value || null;
        d.personalRatingIntervals = getNullableIntInput(view, '#DefaultPersonalRatingIntervals');
        d.personPageSortOption = view.querySelector('#DefaultPersonPageSortOption').value || null;
        d.shuffleContentType = view.querySelector('#DefaultShuffleContentType').value || null;
        d.homeRowsImageType = view.querySelector('#DefaultHomeRowsImageType').value || null;
        d.mediaTypeBadgeBehavior = view.querySelector('#DefaultMediaTypeBadgeBehavior').value || null;
        d.audioRowsSortOrder = view.querySelector('#DefaultAudioRowsSortOrder').value || null;
        d.collectionsRowSortOrder = view.querySelector('#DefaultCollectionsRowSortOrder').value || null;
        d.favoritesRowSortOrder = view.querySelector('#DefaultFavoritesRowSortOrder').value || null;
        d.genresRowSortOrder = view.querySelector('#DefaultGenresRowSortOrder').value || null;
        d.genresRowItemFilter = view.querySelector('#DefaultGenresRowItemFilter').value || null;
        d.playlistsRowSortOrder = view.querySelector('#DefaultPlaylistsRowSortOrder').value || null;
        d.studiosRowSortBy = view.querySelector('#DefaultStudiosRowSortBy').value || null;
        d.studiosRowSortOrder = view.querySelector('#DefaultStudiosRowSortOrder').value || null;
        d.sinceYouWatchedSource = view.querySelector('#DefaultSinceYouWatchedSource').value || null;
        d.sinceYouWatchedSourceType = view.querySelector('#DefaultSinceYouWatchedSourceType').value || null;
        d.sinceYouWatchedSourceItem = view.querySelector('#DefaultSinceYouWatchedSourceItem').value || null;
        d.libraryStyle = view.querySelector('#DefaultLibraryStyle').value || null;
        d.bookLibraryStyle = view.querySelector('#DefaultBookLibraryStyle').value || null;
        d.musicLibraryStyle = view.querySelector('#DefaultMusicLibraryStyle').value || null;
        d.libraryPosterSize = view.querySelector('#DefaultLibraryPosterSize').value || null;
        d.playlistPosterSize = view.querySelector('#DefaultPlaylistPosterSize').value || null;
        d.favoritesViewStyle = view.querySelector('#DefaultFavoritesViewStyle').value || null;
        d.allGenresImageType = view.querySelector('#DefaultAllGenresImageType').value || null;
        d.audioSortOption = view.querySelector('#DefaultAudioSortOption').value || null;
        d.liveTvChannelSortBy = view.querySelector('#DefaultLiveTvChannelSortBy').value || null;
        d.epgMobileView = view.querySelector('#DefaultEpgMobileView').value || null;
        d.mediaBarOverlayColor = view.querySelector('#DefaultMediaBarOverlayColor').value || null;
        d.mediaBarOpacity = getNullableRangeInput(view, '#DefaultMediaBarOpacity');
        collectFormFactorPicker(view, d, '#DefaultOsdButtonsList', 'osdButtonOrder', 'hiddenOsdButtons');

    }

    function broadcast(view) {
        var input = view.querySelector('#BroadcastMessageText');
        var result = view.querySelector('#BroadcastMessageResult');
        var btn = view.querySelector('#BroadcastMessageBtn');
        var message = (input && input.value ? input.value : '').trim();
        if (!message) {
            if (result) { result.style.display = ''; result.style.color = '#d9534f'; result.textContent = 'Please enter a message.'; }
            return;
        }
        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        btn.disabled = true;
        if (result) result.style.display = 'none';
        loading.show();
        fetch(serverUrl + '/Moonfin/Broadcast', { method: 'POST', headers: moonfinAuthHeaders(), body: JSON.stringify({ message: message }) })
            .then(parseJsonResponse)
            .then(function (payload) {
                var deliveries = payload.deliveries != null ? payload.deliveries : payload.Deliveries;
                if (result) { result.style.display = ''; result.style.color = '#52b54b'; result.textContent = 'Message sent to ' + (deliveries || 0) + ' active stream(s).'; }
                if (input) input.value = '';
            })
            .catch(function (error) {
                if (result) { result.style.display = ''; result.style.color = '#d9534f'; result.textContent = error && error.message ? error.message : 'Request failed. Check server logs.'; }
            })
            .finally(function () { btn.disabled = false; loading.hide(); });
    }

    function testMdblistKey(view) {
        var resultEl = view.querySelector('#MdblistActionResult');
        var key = (view.querySelector('#MdblistApiKey').value || '').trim();
        if (resultEl) resultEl.textContent = 'Testing…';
        ApiClient.getJSON(ApiClient.getUrl('Moonfin/MdbList/KeyInfo', key ? { key: key } : {})).then(function (info) {
            if (!resultEl) return;
            if (info && info.success) {
                resultEl.textContent = 'Key ok: ' + info.username +
                    ' (' + (info.plan || (info.isSupporter ? 'Supporter' : 'Free')) + '), ' +
                    (info.apiRequestsCount || 0) + '/' + (info.apiRequests || 0) + ' requests used today.';
            } else {
                resultEl.textContent = (info && info.error) || 'Key test failed.';
            }
        }).catch(function () {
            if (resultEl) resultEl.textContent = 'Key test failed. Could not reach the server.';
        });
    }

    function clearMdblistCache(view) {
        var resultEl = view.querySelector('#MdblistActionResult');
        var btn = view.querySelector('#MdblistClearCacheBtn');
        if (btn) btn.disabled = true;
        if (resultEl) resultEl.textContent = 'Clearing…';
        ApiClient.ajax({
            type: 'POST',
            url: ApiClient.getUrl('Moonfin/MdbList/ClearCache'),
            dataType: 'json'
        }).then(function (result) {
            if (resultEl) {
                resultEl.textContent = 'Cleared ' + ((result && result.removed) || 0) +
                    ' cached ratings. They will refetch as items are viewed.';
            }
        }).catch(function () {
            if (resultEl) resultEl.textContent = 'Could not clear the ratings cache.';
        }).finally(function () {
            if (btn) btn.disabled = false;
        });
    }

    function loadAnimeMarkerDiagnostics(view) {
        var status = view.querySelector('#AnimeMarkerDiagStatus');
        if (!status) return;

        status.textContent = 'Checking every series against the AnimeFillerList catalog...';

        ApiClient.getJSON(ApiClient.getUrl('Moonfin/AnimeMarkers/Diagnostics')).then(function (info) {
            if (!info.catalogLoaded) {
                status.textContent = info.error || 'The AnimeFillerList catalog could not be loaded.';
                return;
            }

            var lines = [
                info.seriesMatched + ' of ' + info.seriesConsidered + ' series matched a show (the catalog holds ' + info.catalogShows + ')',
                info.showsCached + ' shows cached, ' + info.showsPending + ' waiting for the next sync',
                info.episodesClassified + ' episodes classified, ' + info.episodesFlagged + ' of them filler or mixed'
            ];

            if (info.unmatchedCount > 0) {
                lines.push(info.unmatchedCount + ' series matched nothing, for example: ' + (info.unmatched || []).slice(0, 8).join(', '));
            }

            status.innerHTML = lines.map(function (line) { return esc(line); }).join('<br>');
        }, function () {
            status.textContent = 'Could not read the anime marker diagnostics.';
        });
    }

    var ANIME_MARKER_COLORS = {
        Filler: '#e5534b',
        Mixed: '#d29922',
        AnimeCanon: '#3fb950',
        MangaCanon: '#58a6ff'
    };

    var ANIME_MARKER_LABELS = {
        Filler: 'Filler',
        Mixed: 'Mixed',
        AnimeCanon: 'Anime canon',
        MangaCanon: 'Manga canon'
    };

    // Finds the typed series through Emby's own item search. Resolves to null, with the reason
    // on the status line, when no name was typed or nothing matched.
    function findTypedAnimeMarkerSeries(view, busyMessage) {
        var status = view.querySelector('#AnimeMarkerPreviewStatus');
        var name = (view.querySelector('#AnimeMarkerPreviewName').value || '').trim();
        if (!name) {
            status.textContent = 'Type a series name first.';
            return Promise.resolve(null);
        }

        status.textContent = busyMessage(name);

        return ApiClient.getItems(ApiClient.getCurrentUserId(), {
            IncludeItemTypes: 'Series',
            Recursive: true,
            SearchTerm: name,
            Limit: 1
        }).then(function (result) {
            var series = ((result && result.Items) || [])[0] || null;
            if (!series) status.textContent = 'No series called "' + name + '" is in your library.';
            return series;
        });
    }

    function renderAnimeMarkerPreview(view, info) {
        var result = view.querySelector('#AnimeMarkerPreviewResult');
        var status = view.querySelector('#AnimeMarkerPreviewStatus');
        if (!result || !status) return;

        result.innerHTML = '';

        if (!info.matched) {
            status.textContent = info.series + ' did not match any show on AnimeFillerList. ' + (info.hint || '');
            return;
        }

        if (info.pending) {
            status.textContent = info.series + ' matched "' + info.title + '". ' + (info.hint || '');
            return;
        }

        status.innerHTML =
            esc(info.series) + ' matched <strong>' + esc(info.title) + '</strong> (' + esc(info.slug) + ')<br>' +
            'The site lists ' + info.showEpisodes + ' episodes and you have ' + info.libraryEpisodes +
            (info.libraryFiles > info.libraryEpisodes
                ? ' (' + info.libraryFiles + ' files, so some episodes have more than one copy)'
                : '') +
            ', of which ' + info.markedEpisodes + ' got a marker (' + info.fillerEpisodes + ' filler).<br>' +
            'Your library numbers this series <strong>' + esc(info.numbering) + '</strong>' +
            (info.recapKnown ? ', and recap flags were looked up.' : ', and recap flags were not looked up.') +
            '<br>' + describeAnimeMarkerMatching(info);

        var rows = info.episodes || [];
        if (rows.length === 0) return;

        var html = '<table style="width:100%;border-collapse:collapse;font-size:0.85em;">' +
            '<thead><tr style="text-align:left;color:rgba(128,128,128,0.7);">' +
            '<th style="padding:4px 8px;">Episode</th><th style="padding:4px 8px;">Abs</th>' +
            '<th style="padding:4px 8px;">Title</th><th style="padding:4px 8px;">Marker</th>' +
            '</tr></thead><tbody>';

        for (var i = 0; i < rows.length; i++) {
            var row = rows[i];
            var color = ANIME_MARKER_COLORS[row.kind] || 'rgba(128,128,128,0.6)';
            var label = ANIME_MARKER_LABELS[row.kind] || 'no data';
            if (row.recap) {
                label += ' + recap';
            }

            html += '<tr style="border-top:1px solid rgba(128,128,128,0.15);">' +
                '<td style="padding:4px 8px;white-space:nowrap;color:rgba(128,128,128,0.9);">S' +
                String(row.season) + 'E' + String(row.index) + '</td>' +
                '<td style="padding:4px 8px;color:rgba(128,128,128,0.7);">' + String(row.absolute) +
                (row.siteNumber != null && row.siteNumber !== row.absolute ? ' &rarr; #' + String(row.siteNumber) : '') + '</td>' +
                '<td style="padding:4px 8px;">' + esc(row.name || '') + '</td>' +
                '<td style="padding:4px 8px;white-space:nowrap;"><span style="display:inline-block;padding:1px 8px;border-radius:10px;font-size:0.9em;background:' +
                color + '33;color:' + color + ';">' + esc(label) + '</span></td>' +
                '</tr>';
        }

        result.innerHTML = html + '</tbody></table>';
    }

    function describeAnimeMarkerMatching(info) {
        if (info.matchedBy === 'airdate') {
            return 'Episodes were paired by <strong>air date</strong>, because only ' + info.numberAgreements + ' of ' +
                info.datedEpisodes + ' dated episodes aired when the site says their number did. The arrow shows the site&#39;s number.';
        }
        if (info.airDatesKnown === false) {
            return 'Episodes were paired by <strong>number</strong>. This table was cached before air dates were read, so use Fetch now to let them check the numbering.';
        }
        return 'Episodes were paired by <strong>number</strong>' +
            (info.datedEpisodes > 0 ? ' (' + info.numberAgreements + ' of ' + info.datedEpisodes + ' dated episodes agree with the site&#39;s air dates).' : '.');
    }

    function previewAnimeMarkers(view) {
        var status = view.querySelector('#AnimeMarkerPreviewStatus');
        view.querySelector('#AnimeMarkerPreviewResult').innerHTML = '';

        findTypedAnimeMarkerSeries(view, function (name) {
            return 'Looking up "' + name + '"...';
        }).then(function (series) {
            if (!series) return;

            return ApiClient.getJSON(ApiClient.getUrl('Moonfin/AnimeMarkers/Preview', { seriesId: series.Id }))
                .then(function (info) { renderAnimeMarkerPreview(view, info); });
        }).catch(function () {
            status.textContent = 'Could not build the preview.';
        });
    }

    function fetchAnimeMarkersNow(view) {
        var status = view.querySelector('#AnimeMarkerPreviewStatus');
        var btn = view.querySelector('#AnimeMarkerFetchBtn');
        btn.disabled = true;

        findTypedAnimeMarkerSeries(view, function (name) {
            return 'Fetching "' + name + '" from AnimeFillerList, this takes about ten seconds...';
        }).then(function (series) {
            if (!series) return;

            return ApiClient.ajax({
                type: 'POST',
                url: ApiClient.getUrl('Moonfin/AnimeMarkers/Refresh', { seriesId: series.Id }),
                dataType: 'json'
            }).then(function (info) {
                if (!info.matched) {
                    status.textContent = 'That series does not match any show on AnimeFillerList.';
                    return;
                }

                if (!info.fetched) {
                    status.textContent = 'Matched "' + info.slug + '" but the page could not be read. Try again shortly.';
                    return;
                }

                status.textContent = 'Fetched ' + info.episodes + ' episodes for "' + info.slug + '". Building the preview...';
                previewAnimeMarkers(view);
            });
        }).catch(function () {
            status.textContent = 'Could not fetch that series.';
        }).finally(function () {
            btn.disabled = false;
        });
    }

    function loadAnimeMarkerLog(view) {
        var status = view.querySelector('#AnimeMarkerLogStatus');
        var output = view.querySelector('#AnimeMarkerLogOutput');
        if (!status || !output) return;

        status.textContent = 'Reading the marker log...';

        ApiClient.getJSON(ApiClient.getUrl('Moonfin/AnimeMarkers/Log', { lines: 300 })).then(function (info) {
            var lines = info.lines || [];
            if (lines.length === 0) {
                output.textContent = '';
                status.textContent = info.enabled
                    ? 'Logging is on but nothing has been recorded yet. Open a series in the app, then press Show log again.'
                    : 'Logging is off. Tick "Write a marker debug log", save, then reproduce the problem.';
                return;
            }

            output.textContent = lines.join('\n');
            output.scrollTop = output.scrollHeight;
            status.textContent = lines.length + ' lines from ' + info.path;
        }, function () {
            status.textContent = 'Could not read the marker log.';
        });
    }

    function clearAnimeMarkerLog(view) {
        var status = view.querySelector('#AnimeMarkerLogStatus');
        var output = view.querySelector('#AnimeMarkerLogOutput');
        if (!status) return;

        ApiClient.ajax({
            type: 'POST',
            url: ApiClient.getUrl('Moonfin/AnimeMarkers/ClearLog'),
            dataType: 'json'
        }).then(function () {
            if (output) output.textContent = '';
            status.textContent = 'Log cleared. Reproduce the problem, then press Show log.';
        }, function () {
            status.textContent = 'Could not clear the marker log.';
        });
    }

    function clearAnimeMarkerCache(view) {
        var status = view.querySelector('#AnimeMarkerDiagStatus');
        if (!status) return;

        ApiClient.ajax({
            type: 'POST',
            url: ApiClient.getUrl('Moonfin/AnimeMarkers/ClearCache'),
            dataType: 'json'
        }).then(function (result) {
            status.textContent = 'Cleared ' + ((result && result.cleared) || 0) + ' cached shows. Run the Anime Markers Sync task to fetch them again.';
        }, function () {
            status.textContent = 'Could not clear the anime marker cache.';
        });
    }

    var moonfinMessageColors = {
        white: '#e8eaed',
        green: '#4caf6d',
        blue: '#4a9ee0',
        yellow: '#e0b040',
        red: '#e05260'
    };

    var moonfinDeliveryLabels = {
        inbox: 'Notify',
        popup: 'Opens in app'
    };

    function setMessageResult(view, text, color) {
        var result = view.querySelector('#MessageSaveResult');
        if (!result) return;

        if (!text) {
            result.style.display = 'none';
            result.textContent = '';
            return;
        }

        result.style.display = '';
        result.style.color = color || '';
        result.textContent = text;
    }

    // The date inputs work in the admin's own time zone, but the server stores UTC.
    function messageDateToInput(utcValue) {
        if (!utcValue) return '';

        var date = new Date(utcValue);
        if (isNaN(date.getTime())) return '';

        var pad = function (n) { return (n < 10 ? '0' : '') + n; };
        return date.getFullYear() + '-' + pad(date.getMonth() + 1) + '-' + pad(date.getDate()) +
            'T' + pad(date.getHours()) + ':' + pad(date.getMinutes());
    }

    function messageDateFromInput(value) {
        if (!value) return null;
        var date = new Date(value);
        return isNaN(date.getTime()) ? null : date.toISOString();
    }

    function formatMessageDate(utcValue) {
        if (!utcValue) return '';
        var date = new Date(utcValue);
        return isNaN(date.getTime()) ? '' : date.toLocaleString();
    }

    function toggleMessageTargets(view) {
        var audience = view.querySelector('#MessageAudience');
        var row = view.querySelector('#MessageTargetsRow');
        if (!audience || !row) return;
        row.style.display = audience.value === 'users' ? '' : 'none';
    }

    function loadMessageTargetUsers(view) {
        var select = view.querySelector('#MessageTargets');
        if (!select || !ApiClient.getUsers) return Promise.resolve();

        return ApiClient.getUsers().then(function (users) {
            select.innerHTML = '';
            (users || []).forEach(function (user) {
                var option = document.createElement('option');
                option.value = user.Id;
                option.textContent = user.Name;
                select.appendChild(option);
            });
        }).catch(function () {});
    }

    function resetMessageForm(view) {
        view.__moonfinEditingMessageId = null;

        view.querySelector('#MessageTitle').value = '';
        view.querySelector('#MessageBody').value = '';
        view.querySelector('#MessageColor').value = 'white';
        view.querySelector('#MessageDelivery').value = 'inbox';
        view.querySelector('#MessageAudience').value = 'all';
        view.querySelector('#MessageStart').value = '';
        view.querySelector('#MessageEnd').value = '';
        view.querySelector('#MessageActionLabel').value = '';
        view.querySelector('#MessageActionUrl').value = '';

        var targets = view.querySelector('#MessageTargets');
        if (targets) {
            Array.prototype.forEach.call(targets.options, function (option) { option.selected = false; });
        }

        var saveBtn = view.querySelector('#MessageSaveBtn');
        if (saveBtn) saveBtn.querySelector('span').textContent = 'Save Message';

        var resetBtn = view.querySelector('#MessageResetBtn');
        if (resetBtn) resetBtn.style.display = 'none';

        toggleMessageTargets(view);
        setMessageResult(view, '', '');
    }

    function editMessage(view, item) {
        view.__moonfinEditingMessageId = item.Id || item.id || null;

        view.querySelector('#MessageTitle').value = item.Title || item.title || '';
        view.querySelector('#MessageBody').value = item.Body || item.body || '';
        view.querySelector('#MessageColor').value = item.Color || item.color || 'white';
        view.querySelector('#MessageDelivery').value = item.Delivery || item.delivery || 'inbox';
        view.querySelector('#MessageAudience').value = item.Audience || item.audience || 'all';
        view.querySelector('#MessageStart').value = messageDateToInput(item.StartUtc || item.startUtc);
        view.querySelector('#MessageEnd').value = messageDateToInput(item.EndUtc || item.endUtc);
        view.querySelector('#MessageActionLabel').value = item.ActionLabel || item.actionLabel || '';
        view.querySelector('#MessageActionUrl').value = item.ActionUrl || item.actionUrl || '';

        var selected = item.TargetUserIds || item.targetUserIds || [];
        var targets = view.querySelector('#MessageTargets');
        if (targets) {
            Array.prototype.forEach.call(targets.options, function (option) {
                option.selected = selected.some(function (id) {
                    return String(id).toLowerCase() === String(option.value).toLowerCase();
                });
            });
        }

        var saveBtn = view.querySelector('#MessageSaveBtn');
        if (saveBtn) saveBtn.querySelector('span').textContent = 'Update Message';

        var resetBtn = view.querySelector('#MessageResetBtn');
        if (resetBtn) resetBtn.style.display = '';

        toggleMessageTargets(view);
        setMessageResult(view, '', '');

        var titleInput = view.querySelector('#MessageTitle');
        if (titleInput) titleInput.focus();
    }

    // Fields are the server's track properties by name, so another one only needs adding here.
    var POSTER_BADGE_FIELDS = [
        ['Path', 'File path'],
        ['Rating', 'Age rating'],
        ['Audio.Language', 'Audio track: language'],
        ['Audio.Title', 'Audio track: title'],
        ['Audio.Codec', 'Audio track: codec'],
        ['Audio.Profile', 'Audio track: profile'],
        ['Audio.Channels', 'Audio track: channels'],
        ['Audio.Count', 'Audio tracks: how many'],
        ['Audio.LanguageCount', 'Audio tracks: how many languages'],
        ['Video.Height', 'Video: height'],
        ['Video.Width', 'Video: width'],
        ['Video.Codec', 'Video: codec'],
        ['Video.VideoRange', 'Video: HDR type'],
        ['Subtitle.Language', 'Subtitle: language'],
        ['Subtitle.Title', 'Subtitle: title']
    ];

    var LABEL_NUMBER_FIELDS = ['Audio.Channels', 'Audio.Count', 'Audio.LanguageCount', 'Video.Height', 'Video.Width'];

    var LABEL_TEXT_OPERATORS = [['contains', 'contains'], ['is', 'is'], ['oneOf', 'is one of'], ['matches', 'matches pattern']];

    var LABEL_NUMBER_OPERATORS = [['atLeast', 'is at least'], ['moreThan', 'is more than'], ['atMost', 'is at most'], ['lessThan', 'is less than'], ['is', 'is']];

    // The path and a count are one value, so they read "when" or "unless" rather than
    // naming tracks.
    function labelMatchChoices(field) {
        return field === 'Path' || field === 'Rating' || /Count$/.test(field)
            ? [['any', 'When'], ['none', 'Unless']]
            : [['any', 'Any'], ['none', 'No'], ['every', 'Every']];
    }

    // The tests for the field. A stored test from the other list stays offered, so a
    // saved rule like "Video: height matches 2160" isn't changed behind the admin's back.
    function labelOperatorChoices(field, keep) {
        var list = LABEL_NUMBER_FIELDS.indexOf(field) !== -1 ? LABEL_NUMBER_OPERATORS : LABEL_TEXT_OPERATORS;
        var kept = LABEL_TEXT_OPERATORS.concat(LABEL_NUMBER_OPERATORS).filter(function(choice) { return choice[0] === keep; })[0];
        return kept && list.indexOf(kept) === -1 ? list.concat([kept]) : list;
    }

    // Keeps the test and the tracks valid for the field. On load, a rule saved by the first
    // version has its "does not match" turned into "No" with a pattern, and any test the
    // server knows is kept. When the admin picks another field, the test follows it.
    function normalizeLabelCondition(condition, fieldChanged) {
        if (condition.Operator === 'notMatches') {
            condition.Operator = 'matches';
            condition.Match = 'none';
        }

        var operators = labelOperatorChoices(condition.Field, fieldChanged ? null : condition.Operator);
        if (!operators.some(function(choice) { return choice[0] === condition.Operator; })) {
            condition.Operator = operators[0][0];
        }

        var matches = labelMatchChoices(condition.Field);
        if (!matches.some(function(choice) { return choice[0] === condition.Match; })) {
            condition.Match = 'any';
        }

        return condition;
    }

    var POSTER_BADGE_DEFAULT_COLOR = '#2563eb';

    var LABEL_CHOICES = {
        Style: [['solid', 'Solid'], ['glass', 'Glass'], ['outline', 'Outline'], ['dark', 'Dark'], ['light', 'Light']],
        Shape: [['rounded', 'Rounded'], ['pill', 'Pill'], ['square', 'Square']],
        Size: [['small', 'Small'], ['medium', 'Medium'], ['large', 'Large'], ['xlarge', 'Extra large']],
        Corner: [['topLeft', 'Top left'], ['topRight', 'Top right'], ['bottomLeft', 'Bottom left'], ['bottomRight', 'Bottom right']]
    };

    var LABEL_PROFILES = [['tv', 'TV'], ['desktop', 'Desktop'], ['mobile', 'Mobile']];

    var LABEL_PRESET_GROUPS = [['resolution', 'Resolution'], ['hdr', 'Dynamic range'], ['audio', 'Audio format'], ['channels', 'Channels'], ['codec', 'Video codec'], ['release', 'Release'], ['rating', 'Age rating']];

    // The icons a label can carry: id, name, and the Material glyph the apps draw. Kept
    // in step with PosterBadgeMatcher.Icons and poster_badges.dart.
    var LABEL_ICONS = [
        ['contrast', 'Contrast', '<path d="M12,22c5.52,0,10-4.48,10-10S17.52,2,12,2S2,6.48,2,12S6.48,22,12,22z M13,4.07c3.94,0.49,7,3.85,7,7.93s-3.05,7.44-7,7.93 V4.07z"/>'],
        ['hdr_on', 'HDR', '<path d="M21 11.5v-1c0-.8-.7-1.5-1.5-1.5H16v6h1.5v-2h1.1l.9 2H21l-.9-2.1c.5-.3.9-.8.9-1.4zm-1.5 0h-2v-1h2v1zm-13-.5h-2V9H3v6h1.5v-2.5h2V15H8V9H6.5v2zM13 9H9.5v6H13c.8 0 1.5-.7 1.5-1.5v-3c0-.8-.7-1.5-1.5-1.5zm0 4.5h-2v-3h2v3z"/>'],
        ['high_quality', 'High quality', '<path d="M19 4H5c-1.11 0-2 .9-2 2v12c0 1.1.89 2 2 2h14c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2zm-8 11H9.5v-2h-2v2H6V9h1.5v2.5h2V9H11v6zm7-1c0 .55-.45 1-1 1h-.75v1.5h-1.5V15H14c-.55 0-1-.45-1-1v-4c0-.55.45-1 1-1h3c.55 0 1 .45 1 1v4zm-3.5-.5h2v-3h-2v3z"/>'],
        ['movie', 'Film', '<path d="M18 4l2 4h-3l-2-4h-2l2 4h-3l-2-4H8l2 4H7L5 4H4c-1.1 0-1.99.9-1.99 2L2 18c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V4h-4z"/>'],
        ['theaters', 'Cinema', '<path d="M18 3v2h-2V3H8v2H6V3H4v18h2v-2h2v2h8v-2h2v2h2V3h-2zM8 17H6v-2h2v2zm0-4H6v-2h2v2zm0-4H6V7h2v2zm10 8h-2v-2h2v2zm0-4h-2v-2h2v2zm0-4h-2V7h2v2z"/>'],
        ['aspect_ratio', 'Aspect ratio', '<path d="M19 12h-2v3h-3v2h5v-5zM7 9h3V7H5v5h2V9zm14-6H3c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h18c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm0 16.01H3V4.99h18v14.02z"/>'],
        ['surround_sound', 'Surround sound', '<path d="M20 4H4c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2zM7.76 16.24l-1.41 1.41C4.78 16.1 4 14.05 4 12c0-2.05.78-4.1 2.34-5.66l1.41 1.41C6.59 8.93 6 10.46 6 12s.59 3.07 1.76 4.24zM12 16c-2.21 0-4-1.79-4-4s1.79-4 4-4 4 1.79 4 4-1.79 4-4 4zm5.66 1.66l-1.41-1.41C17.41 15.07 18 13.54 18 12s-.59-3.07-1.76-4.24l1.41-1.41C19.22 7.9 20 9.95 20 12c0 2.05-.78 4.1-2.34 5.66zM12 10c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2z"/>'],
        ['speaker', 'Speaker', '<path d="M17 2H7c-1.1 0-2 .9-2 2v16c0 1.1.9 1.99 2 1.99L17 22c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zm-5 2c1.1 0 2 .9 2 2s-.9 2-2 2c-1.11 0-2-.9-2-2s.89-2 2-2zm0 16c-2.76 0-5-2.24-5-5s2.24-5 5-5 5 2.24 5 5-2.24 5-5 5zm0-8c-1.66 0-3 1.34-3 3s1.34 3 3 3 3-1.34 3-3-1.34-3-3-3z"/>'],
        ['graphic_eq', 'Equaliser', '<path d="M7 18h2V6H7v12zm4 4h2V2h-2v20zm-8-8h2v-4H3v4zm12 4h2V6h-2v12zm4-8v4h2v-4h-2z"/>'],
        ['album', 'Disc', '<path d="M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 14.5c-2.49 0-4.5-2.01-4.5-4.5S9.51 7.5 12 7.5s4.5 2.01 4.5 4.5-2.01 4.5-4.5 4.5zm0-5.5c-.55 0-1 .45-1 1s.45 1 1 1 1-.45 1-1-.45-1-1-1z"/>'],
        ['translate', 'Languages', '<path d="M12.87 15.07l-2.54-2.51.03-.03c1.74-1.94 2.98-4.17 3.71-6.53H17V4h-7V2H8v2H1v1.99h11.17C11.5 7.92 10.44 9.75 9 11.35 8.07 10.32 7.3 9.19 6.69 8h-2c.73 1.63 1.73 3.17 2.98 4.56l-5.09 5.02L4 19l5-5 3.11 3.11.76-2.04zM18.5 10h-2L12 22h2l1.12-3h4.75L21 22h2l-4.5-12zm-2.62 7l1.62-4.33L19.12 17h-3.24z"/>'],
        ['subtitles', 'Subtitles', '<path d="M20 4H4c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2zM4 12h4v2H4v-2zm10 6H4v-2h10v2zm6 0h-4v-2h4v2zm0-4H10v-2h10v2z"/>'],
        ['record_voice_over', 'Dub', '<circle cx="9" cy="9" r="4"/><path d="M9 15c-2.67 0-8 1.34-8 4v2h16v-2c0-2.66-5.33-4-8-4zm7.76-9.64l-1.68 1.69c.84 1.18.84 2.71 0 3.89l1.68 1.69c2.02-2.02 2.02-5.07 0-7.27zM20.07 2l-1.63 1.63c2.77 3.02 2.77 7.56 0 10.74L20.07 16c3.9-3.89 3.91-9.95 0-14z"/>'],
        ['star', 'Star', '<path d="M12 17.27 18.18 21l-1.64-7.03L22 9.24l-7.19-.61L12 2 9.19 8.63 2 9.24l5.46 4.73L5.82 21z"/>'],
        ['check_circle', 'Check', '<path d="M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-2 15-5-5 1.41-1.41L10 14.17l7.59-7.59L19 8l-9 9z"/>'],
        ['person', 'Person', '<path d="M12 12c2.21 0 4-1.79 4-4s-1.79-4-4-4-4 1.79-4 4 1.79 4 4 4zm0 2c-2.67 0-8 1.34-8 4v2h16v-2c0-2.66-5.33-4-8-4z"/>'],
        ['family_restroom', 'Family', '<path d="M15.99 3.97C15.99 2.89 16.88 2 18.01 2C19.14 2 20.03 2.89 20.03 3.97C20.03 5.1 19.14 5.99 18.01 5.99C16.88 5.99 15.99 5.1 15.99 3.97ZM20.03 22V15.99H22.52L19.98 8.38C19.7 7.54 18.95 6.98 18.06 6.98H17.96C17.07 6.98 16.32 7.54 16.04 8.38L15.19 10.97C16.27 11.53 17.02 12.7 17.02 14.02V22H20.03ZM12.52 11.48C13.31 11.48 14.02 10.83 14.02 9.98C14.02 9.18 13.31 8.48 12.52 8.48C11.67 8.48 11.01 9.18 11.01 9.98C11.01 10.83 11.67 11.48 12.52 11.48ZM5.47 5.99C6.6 5.99 7.49 5.1 7.49 3.97C7.49 2.89 6.6 2 5.47 2C4.39 2 3.5 2.89 3.5 3.97C3.5 5.1 4.39 5.99 5.47 5.99ZM7.49 22V15H9V9C9 7.92 8.1 6.98 6.98 6.98H3.97C2.89 6.98 2 7.92 2 9V15H3.5V22H7.49ZM14.02 22V18.01H15V14.02C15 13.17 14.3 12.52 13.5 12.52H11.48C10.69 12.52 9.98 13.17 9.98 14.02V18.01H11.01V22H14.02Z"/>'],
        ['child_care', 'Child', '<path d="M13.27 10.5C13.27 9.79 13.83 9.23 14.49 9.23C15.19 9.23 15.76 9.79 15.76 10.5C15.76 11.2 15.19 11.77 14.49 11.77C13.83 11.77 13.27 11.2 13.27 10.5ZM8.24 10.5C8.24 9.79 8.81 9.23 9.51 9.23C10.17 9.23 10.73 9.79 10.73 10.5C10.73 11.2 10.17 11.77 9.51 11.77C8.81 11.77 8.24 11.2 8.24 10.5ZM22.94 12.66C22.99 12.47 23.03 12.23 23.03 12C23.03 11.77 22.99 11.53 22.94 11.34C22.7 9.84 21.58 8.57 20.12 8.15C19.61 7.02 18.85 6.04 17.96 5.24C16.37 3.83 14.3 2.99 12 2.99C9.7 2.99 7.63 3.83 6.04 5.24C5.15 6.04 4.39 7.07 3.88 8.15C2.42 8.57 1.3 9.79 1.06 11.34C1.01 11.53 0.97 11.77 0.97 12C0.97 12.23 1.01 12.47 1.06 12.66C1.3 14.16 2.42 15.43 3.88 15.85C4.39 16.93 5.15 17.92 6.04 18.71C7.63 20.17 9.7 21.01 12 21.01C14.3 21.01 16.37 20.17 17.96 18.71C18.9 17.92 19.65 16.93 20.17 15.85C21.58 15.43 22.7 14.21 22.94 12.66ZM19 14.02C18.9 14.02 18.81 13.97 18.71 13.97C18.53 14.63 18.24 15.29 17.87 15.85C16.6 17.73 14.44 19 12 19C9.56 19 7.4 17.73 6.13 15.85C5.76 15.29 5.47 14.63 5.29 13.97C5.19 13.97 5.1 14.02 5 14.02C3.88 14.02 2.99 13.08 2.99 12C2.99 10.92 3.88 9.98 5 9.98C5.1 9.98 5.19 10.03 5.29 10.03C5.47 9.37 5.76 8.71 6.13 8.15C7.4 6.27 9.56 5 12 5C14.44 5 16.6 6.27 17.87 8.15C18.24 8.71 18.53 9.37 18.71 10.03C18.81 10.03 18.9 9.98 19 9.98C20.12 9.98 21.01 10.92 21.01 12C21.01 13.08 20.12 14.02 19 14.02ZM7.49 14.02C8.24 15.76 9.98 17.02 12 17.02C14.02 17.02 15.76 15.76 16.51 14.02H7.49Z"/>'],
        ['escalator_warning', 'Parental guidance', '<path d="M6.51 2C7.59 2 8.48 2.89 8.48 3.97C8.48 5.1 7.59 5.99 6.51 5.99C5.38 5.99 4.49 5.1 4.49 3.97C4.49 2.89 5.38 2 6.51 2ZM15.52 9.51C15.52 10.31 16.18 11.01 17.02 11.01C17.82 11.01 18.53 10.31 18.53 9.51C18.53 8.67 17.82 8.01 17.02 8.01C16.18 8.01 15.52 8.67 15.52 9.51ZM18.53 12H15.66C15.1 12 14.54 12.33 14.21 12.85L13.31 14.21L9.7 8.01C9.32 7.35 8.67 7.02 8.01 6.98H5C3.88 6.98 2.99 7.92 2.99 9V15H4.49V22H9.51V11.62L12.05 15.99H14.25L15 14.91V22H19V17.02H20.03V13.5C20.03 12.7 19.32 12 18.53 12Z"/>'],
        ['18_up_rating', 'Adults only (18)', '<path d="M12.99 12.52H14.49V14.02H12.99V12.52ZM12.99 9.98H14.49V11.48H12.99V9.98ZM19 2.99H5C3.88 2.99 2.99 3.88 2.99 5V19C2.99 20.12 3.88 21.01 5 21.01H19C20.12 21.01 21.01 20.12 21.01 19V5C21.01 3.88 20.12 2.99 19 2.99ZM9.98 15H8.48V10.5H6.98V9H9.98V15ZM15.99 14.02C15.99 14.54 15.57 15 15 15H12.52C11.95 15 11.48 14.54 11.48 14.02V9.98C11.48 9.46 11.95 9 12.52 9H15C15.57 9 15.99 9.46 15.99 9.98V14.02Z"/>'],
        ['warning', 'Warning', '<path d="M0.97 21.01H23.03L12 2L0.97 21.01ZM12.99 18.01H11.01V15.99H12.99V18.01ZM12.99 14.02H11.01V9.98H12.99V14.02Z"/>']
    ];

    // Country and region flags, by code and name, sorted by name. The images come from
    // the plugin's own assets, the same files the apps ship.
    var LABEL_FLAGS = [
        ['af', 'Afghanistan'],
        ['ax', 'Aland Islands'],
        ['al', 'Albania'],
        ['dz', 'Algeria'],
        ['as', 'American Samoa'],
        ['ad', 'Andorra'],
        ['ao', 'Angola'],
        ['ai', 'Anguilla'],
        ['aq', 'Antarctica'],
        ['ag', 'Antigua and Barbuda'],
        ['ar', 'Argentina'],
        ['am', 'Armenia'],
        ['aw', 'Aruba'],
        ['sh-ac', 'Ascension Island'],
        ['au', 'Australia'],
        ['at', 'Austria'],
        ['az', 'Azerbaijan'],
        ['bs', 'Bahamas'],
        ['bh', 'Bahrain'],
        ['bd', 'Bangladesh'],
        ['bb', 'Barbados'],
        ['es-pv', 'Basque Country'],
        ['by', 'Belarus'],
        ['be', 'Belgium'],
        ['bz', 'Belize'],
        ['bj', 'Benin'],
        ['bm', 'Bermuda'],
        ['bt', 'Bhutan'],
        ['bo', 'Bolivia'],
        ['bq', 'Bonaire, Sint Eustatius and Saba'],
        ['ba', 'Bosnia and Herzegovina'],
        ['bw', 'Botswana'],
        ['bv', 'Bouvet Island'],
        ['br', 'Brazil'],
        ['io', 'British Indian Ocean Territory'],
        ['bn', 'Brunei Darussalam'],
        ['bg', 'Bulgaria'],
        ['bf', 'Burkina Faso'],
        ['bi', 'Burundi'],
        ['cv', 'Cabo Verde'],
        ['kh', 'Cambodia'],
        ['cm', 'Cameroon'],
        ['ca', 'Canada'],
        ['ic', 'Canary Islands'],
        ['es-ct', 'Catalonia'],
        ['ky', 'Cayman Islands'],
        ['cf', 'Central African Republic'],
        ['cefta', 'Central European Free Trade Agreement'],
        ['td', 'Chad'],
        ['cl', 'Chile'],
        ['cn', 'China'],
        ['cx', 'Christmas Island'],
        ['cp', 'Clipperton Island'],
        ['cc', 'Cocos (Keeling) Islands'],
        ['co', 'Colombia'],
        ['km', 'Comoros'],
        ['ck', 'Cook Islands'],
        ['cr', 'Costa Rica'],
        ['hr', 'Croatia'],
        ['cu', 'Cuba'],
        ['cw', 'Curaçao'],
        ['cy', 'Cyprus'],
        ['cz', 'Czech Republic'],
        ['ci', 'Côte d\'Ivoire'],
        ['cd', 'Democratic Republic of the Congo'],
        ['dk', 'Denmark'],
        ['dg', 'Diego Garcia'],
        ['dj', 'Djibouti'],
        ['dm', 'Dominica'],
        ['do', 'Dominican Republic'],
        ['eac', 'East African Community'],
        ['ec', 'Ecuador'],
        ['eg', 'Egypt'],
        ['sv', 'El Salvador'],
        ['gb-eng', 'England'],
        ['gq', 'Equatorial Guinea'],
        ['er', 'Eritrea'],
        ['ee', 'Estonia'],
        ['sz', 'Eswatini'],
        ['et', 'Ethiopia'],
        ['eu', 'Europe'],
        ['fk', 'Falkland Islands'],
        ['fo', 'Faroe Islands'],
        ['fm', 'Federated States of Micronesia'],
        ['fj', 'Fiji'],
        ['fi', 'Finland'],
        ['fr', 'France'],
        ['gf', 'French Guiana'],
        ['pf', 'French Polynesia'],
        ['tf', 'French Southern Territories'],
        ['ga', 'Gabon'],
        ['es-ga', 'Galicia'],
        ['gm', 'Gambia'],
        ['ge', 'Georgia'],
        ['de', 'Germany'],
        ['gh', 'Ghana'],
        ['gi', 'Gibraltar'],
        ['gr', 'Greece'],
        ['gl', 'Greenland'],
        ['gd', 'Grenada'],
        ['gp', 'Guadeloupe'],
        ['gu', 'Guam'],
        ['gt', 'Guatemala'],
        ['gg', 'Guernsey'],
        ['gn', 'Guinea'],
        ['gw', 'Guinea-Bissau'],
        ['gy', 'Guyana'],
        ['ht', 'Haiti'],
        ['hm', 'Heard Island and McDonald Islands'],
        ['va', 'Holy See'],
        ['hn', 'Honduras'],
        ['hk', 'Hong Kong'],
        ['hu', 'Hungary'],
        ['is', 'Iceland'],
        ['in', 'India'],
        ['id', 'Indonesia'],
        ['ir', 'Iran'],
        ['iq', 'Iraq'],
        ['ie', 'Ireland'],
        ['im', 'Isle of Man'],
        ['il', 'Israel'],
        ['it', 'Italy'],
        ['jm', 'Jamaica'],
        ['jp', 'Japan'],
        ['je', 'Jersey'],
        ['jo', 'Jordan'],
        ['kz', 'Kazakhstan'],
        ['ke', 'Kenya'],
        ['ki', 'Kiribati'],
        ['xk', 'Kosovo'],
        ['kw', 'Kuwait'],
        ['kg', 'Kyrgyzstan'],
        ['la', 'Laos'],
        ['lv', 'Latvia'],
        ['arab', 'League of Arab States'],
        ['lb', 'Lebanon'],
        ['ls', 'Lesotho'],
        ['lr', 'Liberia'],
        ['ly', 'Libya'],
        ['li', 'Liechtenstein'],
        ['lt', 'Lithuania'],
        ['lu', 'Luxembourg'],
        ['mo', 'Macau'],
        ['mg', 'Madagascar'],
        ['mw', 'Malawi'],
        ['my', 'Malaysia'],
        ['mv', 'Maldives'],
        ['ml', 'Mali'],
        ['mt', 'Malta'],
        ['mh', 'Marshall Islands'],
        ['mq', 'Martinique'],
        ['mr', 'Mauritania'],
        ['mu', 'Mauritius'],
        ['yt', 'Mayotte'],
        ['mx', 'Mexico'],
        ['md', 'Moldova'],
        ['mc', 'Monaco'],
        ['mn', 'Mongolia'],
        ['me', 'Montenegro'],
        ['ms', 'Montserrat'],
        ['ma', 'Morocco'],
        ['mz', 'Mozambique'],
        ['mm', 'Myanmar'],
        ['na', 'Namibia'],
        ['nr', 'Nauru'],
        ['np', 'Nepal'],
        ['nl', 'Netherlands'],
        ['nc', 'New Caledonia'],
        ['nz', 'New Zealand'],
        ['ni', 'Nicaragua'],
        ['ne', 'Niger'],
        ['ng', 'Nigeria'],
        ['nu', 'Niue'],
        ['nf', 'Norfolk Island'],
        ['kp', 'North Korea'],
        ['mk', 'North Macedonia'],
        ['gb-nir', 'Northern Ireland'],
        ['mp', 'Northern Mariana Islands'],
        ['no', 'Norway'],
        ['om', 'Oman'],
        ['pc', 'Pacific Community'],
        ['pk', 'Pakistan'],
        ['pw', 'Palau'],
        ['pa', 'Panama'],
        ['pg', 'Papua New Guinea'],
        ['py', 'Paraguay'],
        ['pe', 'Peru'],
        ['ph', 'Philippines'],
        ['pn', 'Pitcairn'],
        ['pl', 'Poland'],
        ['pt', 'Portugal'],
        ['pr', 'Puerto Rico'],
        ['qa', 'Qatar'],
        ['cg', 'Republic of the Congo'],
        ['ro', 'Romania'],
        ['ru', 'Russia'],
        ['rw', 'Rwanda'],
        ['re', 'Réunion'],
        ['bl', 'Saint Barthélemy'],
        ['sh-hl', 'Saint Helena'],
        ['sh', 'Saint Helena, Ascension and Tristan da Cunha'],
        ['kn', 'Saint Kitts and Nevis'],
        ['lc', 'Saint Lucia'],
        ['mf', 'Saint Martin'],
        ['pm', 'Saint Pierre and Miquelon'],
        ['vc', 'Saint Vincent and the Grenadines'],
        ['ws', 'Samoa'],
        ['sm', 'San Marino'],
        ['st', 'Sao Tome and Principe'],
        ['sa', 'Saudi Arabia'],
        ['gb-sct', 'Scotland'],
        ['sn', 'Senegal'],
        ['rs', 'Serbia'],
        ['sc', 'Seychelles'],
        ['sl', 'Sierra Leone'],
        ['sg', 'Singapore'],
        ['sx', 'Sint Maarten'],
        ['sk', 'Slovakia'],
        ['si', 'Slovenia'],
        ['sb', 'Solomon Islands'],
        ['so', 'Somalia'],
        ['za', 'South Africa'],
        ['gs', 'South Georgia and the South Sandwich Islands'],
        ['kr', 'South Korea'],
        ['ss', 'South Sudan'],
        ['es', 'Spain'],
        ['lk', 'Sri Lanka'],
        ['ps', 'State of Palestine'],
        ['sd', 'Sudan'],
        ['sr', 'Suriname'],
        ['sj', 'Svalbard and Jan Mayen'],
        ['se', 'Sweden'],
        ['ch', 'Switzerland'],
        ['sy', 'Syria'],
        ['tw', 'Taiwan'],
        ['tj', 'Tajikistan'],
        ['tz', 'Tanzania'],
        ['th', 'Thailand'],
        ['tl', 'Timor-Leste'],
        ['tg', 'Togo'],
        ['tk', 'Tokelau'],
        ['to', 'Tonga'],
        ['tt', 'Trinidad and Tobago'],
        ['sh-ta', 'Tristan da Cunha'],
        ['tn', 'Tunisia'],
        ['tm', 'Turkmenistan'],
        ['tc', 'Turks and Caicos Islands'],
        ['tv', 'Tuvalu'],
        ['tr', 'Türkiye'],
        ['ug', 'Uganda'],
        ['ua', 'Ukraine'],
        ['ae', 'United Arab Emirates'],
        ['gb', 'United Kingdom'],
        ['un', 'United Nations'],
        ['um', 'United States Minor Outlying Islands'],
        ['us', 'United States of America'],
        ['uy', 'Uruguay'],
        ['uz', 'Uzbekistan'],
        ['vu', 'Vanuatu'],
        ['ve', 'Venezuela'],
        ['vn', 'Vietnam'],
        ['vg', 'Virgin Islands (British)'],
        ['vi', 'Virgin Islands (U.S.)'],
        ['gb-wls', 'Wales'],
        ['wf', 'Wallis and Futuna'],
        ['eh', 'Western Sahara'],
        ['ye', 'Yemen'],
        ['zm', 'Zambia'],
        ['zw', 'Zimbabwe']
    ];

    function labelFlag(id) {
        return /^flag-/.test(id || '') ? LABEL_FLAGS.filter(function(flag) { return 'flag-' + flag[0] === id; })[0] : null;
    }

    function labelIconSvg(id) {
        var flag = labelFlag(id);
        if (flag) {
            return '<img class="labelsFlag" src="' + ApiClient.getUrl('Moonfin/Assets/' + id + '.svg') + '" alt="" />';
        }

        var icon = LABEL_ICONS.filter(function(entry) { return entry[0] === id; })[0];
        return icon ? '<svg viewBox="0 0 24 24" aria-hidden="true">' + icon[2] + '</svg>' : '';
    }

    function labelIconName(id) {
        var flag = labelFlag(id);
        if (flag) {
            return 'Flag of ' + flag[1];
        }

        var icon = LABEL_ICONS.filter(function(entry) { return entry[0] === id; })[0];
        return icon ? icon[1] : '';
    }

    // A label as the apps draw it: the icon, then the text, either of them alone.
    function labelBadgeHtml(look, text, baseFont) {
        var label = (text || '').trim();

        // A flag alone is its own shape: no fill, no padding, as tall as a text label
        // (its 1.3 line plus the padding) so it lines up with the labels around it.
        if (!label && labelFlag(look.icon)) {
            var scale = LABEL_SIZE_SCALE[look.size] || 1;
            var height = baseFont * scale * 1.3 + 4 * scale;
            var radius = look.shape === 'square' ? 0 : (look.shape === 'pill' ? 5 : 3) * scale;
            return '<span class="labelsBadge labelsBareFlag" role="img" aria-label="' + esc(labelIconName(look.icon)) + '" style="border-radius:' + radius + 'px;">'
                + '<img class="labelsFlag" src="' + ApiClient.getUrl('Moonfin/Assets/' + look.icon + '.svg') + '" alt="" style="width:' + height * 4 / 3 + 'px;height:' + height + 'px;border-radius:' + radius + 'px;" />'
                + '</span>';
        }

        var icon = labelIconSvg(look.icon);
        var shape = Object.assign({}, look, { iconOnly: !!icon && !label });
        return '<span class="labelsBadge" style="' + labelBadgeCss(shape, baseFont) + '"'
            + (!label && icon ? ' role="img" aria-label="' + esc(labelIconName(look.icon)) + '"' : '') + '>'
            + icon + (label ? '<span>' + esc(label) + '</span>' : '') + '</span>';
    }

    // A rule's name in the list, for a label that may only be an icon.
    function labelRuleName(rule) {
        return rule.Label.trim() || (labelFlag(rule.Icon) ? labelIconName(rule.Icon) : rule.Icon ? labelIconName(rule.Icon) + ' icon' : 'New label');
    }

    // Same scale as the apps, so the preview matches what people see.
    var LABEL_SIZE_SCALE = { small: 0.8, medium: 1, large: 1.25, xlarge: 1.5 };

    var posterBadgeRules = [];
    // Replaced once the config loads; filled now so nothing draws "undefined" before that.
    var posterBadgeDefaults = { Style: 'solid', Shape: 'rounded', Size: 'medium', Corner: 'topLeft', Opacity: 100, MaxPerCorner: 2 };
    var posterBadgePresets = [];
    var labelUsers = [];

    // The random poster, and the file being tested with its last answer.
    var labelPreviewItem = null;
    var labelTestItem = null;
    var labelTestResult = null;
    var labelTestError = '';
    var labelTestTimer = null;
    var labelSearchTimer = null;

    function newPosterBadgeCondition() {
        return { Field: 'Audio.Title', Match: 'any', Operator: 'contains', Value: '' };
    }

    // The stored rules can come back in either casing, depending on the server's serializer.
    function posterBadgeValue(source, key) {
        return source[key] !== undefined ? source[key] : source[key.charAt(0).toLowerCase() + key.slice(1)];
    }

    // The server reads user ids as guids, dashed or not, so the page compares them the same way.
    function labelUserId(id) {
        return String(id || '').replace(/-/g, '').toLowerCase();
    }

    function labelHex(value, fallback) {
        return /^#[0-9a-f]{6}$/i.test(value || '') ? value.toLowerCase() : fallback;
    }

    function labelChoice(key, value, fallback) {
        var found = LABEL_CHOICES[key].filter(function(choice) { return choice[0] === value; })[0];
        return found ? found[0] : fallback;
    }

    function setPosterBadgeRules(view, rules, defaults) {
        defaults = defaults || {};
        var opacity = Number(posterBadgeValue(defaults, 'Opacity'));
        var max = Number(posterBadgeValue(defaults, 'MaxPerCorner'));
        posterBadgeDefaults = {
            Style: labelChoice('Style', posterBadgeValue(defaults, 'Style'), 'solid'),
            Shape: labelChoice('Shape', posterBadgeValue(defaults, 'Shape'), 'rounded'),
            Size: labelChoice('Size', posterBadgeValue(defaults, 'Size'), 'medium'),
            Corner: labelChoice('Corner', posterBadgeValue(defaults, 'Corner'), 'topLeft'),
            Opacity: opacity >= 10 && opacity <= 100 ? opacity : 100,
            MaxPerCorner: max >= 1 && max <= 5 ? max : 2
        };

        posterBadgeRules = (rules || []).filter(Boolean).map(function(rule) {
            var ruleOpacity = posterBadgeValue(rule, 'Opacity');
            return {
                Label: posterBadgeValue(rule, 'Label') || '',
                Icon: posterBadgeValue(rule, 'Icon') || '',
                // The colour picker only takes #rrggbb.
                Color: labelHex(posterBadgeValue(rule, 'Color'), POSTER_BADGE_DEFAULT_COLOR),
                TextColor: labelHex(posterBadgeValue(rule, 'TextColor'), ''),
                Enabled: posterBadgeValue(rule, 'Enabled') !== false,
                Preset: posterBadgeValue(rule, 'Preset') || '',
                RatingCountry: posterBadgeValue(rule, 'RatingCountry') || '',
                // One colour per band, so a bad one takes the label's colour, as on the server, and the rest keep their place.
                AgeColors: (posterBadgeValue(rule, 'AgeColors') || []).map(function(color) { return labelHex(color, labelHex(posterBadgeValue(rule, 'Color'), POSTER_BADGE_DEFAULT_COLOR)); }),
                AgeIcons: (posterBadgeValue(rule, 'AgeIcons') || []).slice(),
                Style: labelChoice('Style', posterBadgeValue(rule, 'Style'), ''),
                Shape: labelChoice('Shape', posterBadgeValue(rule, 'Shape'), ''),
                Size: labelChoice('Size', posterBadgeValue(rule, 'Size'), ''),
                Corner: labelChoice('Corner', posterBadgeValue(rule, 'Corner'), ''),
                Opacity: ruleOpacity === null || ruleOpacity === undefined ? null : Number(ruleOpacity),
                UserIds: (posterBadgeValue(rule, 'UserIds') || []).map(labelUserId).filter(function(id, i, all) { return id && all.indexOf(id) === i; }),
                Profiles: (posterBadgeValue(rule, 'Profiles') || []).slice(),
                Conditions: (posterBadgeValue(rule, 'Conditions') || []).filter(Boolean).map(function(condition) {
                    return normalizeLabelCondition({
                        Field: posterBadgeValue(condition, 'Field') || 'Path',
                        Match: posterBadgeValue(condition, 'Match') || 'any',
                        Operator: posterBadgeValue(condition, 'Operator') || 'contains',
                        Value: posterBadgeValue(condition, 'Value') || ''
                    });
                })
            };
        });
        renderLabels(view);
    }

    function getPosterBadgeRules() {
        return posterBadgeRules.map(function(rule) {
            return {
                Label: rule.Label.trim(),
                Icon: rule.Icon || null,
                Color: rule.Color,
                TextColor: rule.TextColor || null,
                Enabled: rule.Enabled,
                Preset: rule.Preset || null,
                RatingCountry: rule.RatingCountry || null,
                AgeColors: rule.Preset === 'ageRating' && rule.AgeColors.length === LABEL_AGE_BANDS.length ? rule.AgeColors : [],
                AgeIcons: rule.Preset === 'ageRating' && rule.AgeColors.length === LABEL_AGE_BANDS.length ? LABEL_AGE_BANDS.map(function(band, i) { return rule.AgeIcons[i] || ''; }) : [],
                Style: rule.Style || null,
                Shape: rule.Shape || null,
                Size: rule.Size || null,
                Corner: rule.Corner || null,
                Opacity: rule.Opacity,
                UserIds: rule.UserIds,
                Profiles: rule.Profiles,
                Conditions: rule.Preset ? [] : rule.Conditions.map(function(condition) {
                    return { Field: condition.Field, Match: condition.Match, Operator: condition.Operator, Value: condition.Value.trim() };
                })
            };
        });
    }

    function getPosterBadgeDefaults() {
        return {
            Style: posterBadgeDefaults.Style,
            Shape: posterBadgeDefaults.Shape,
            Size: posterBadgeDefaults.Size,
            Corner: posterBadgeDefaults.Corner,
            Opacity: posterBadgeDefaults.Opacity,
            MaxPerCorner: posterBadgeDefaults.MaxPerCorner
        };
    }

    function labelLuminance(hex) {
        var value = parseInt(String(hex || '').slice(1), 16) || 0;
        var channel = function(c) {
            c /= 255;
            return c <= 0.03928 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);
        };
        return 0.2126 * channel((value >> 16) & 255) + 0.7152 * channel((value >> 8) & 255) + 0.0722 * channel(value & 255);
    }

    // Flutter's own cut-off for dark or light text over a colour, so the preview reads like the apps.
    function posterBadgeTextColor(hex) {
        return Math.pow(labelLuminance(hex) + 0.05, 2) > 0.15 ? '#000000' : '#ffffff';
    }

    function labelRgba(hex, alpha) {
        var value = parseInt(String(hex || '').slice(1), 16) || 0;
        return 'rgba(' + ((value >> 16) & 255) + ', ' + ((value >> 8) & 255) + ', ' + (value & 255) + ', ' + Math.round(alpha * 1000) / 1000 + ')';
    }

    // The look a rule ends up with, its own settings first and the defaults after.
    function labelLook(rule) {
        return {
            color: rule.Color,
            textColor: rule.TextColor,
            style: rule.Style || posterBadgeDefaults.Style,
            shape: rule.Shape || posterBadgeDefaults.Shape,
            size: rule.Size || posterBadgeDefaults.Size,
            corner: rule.Corner || posterBadgeDefaults.Corner,
            opacity: rule.Opacity === null || rule.Opacity === undefined ? posterBadgeDefaults.Opacity : rule.Opacity,
            icon: rule.Icon
        };
    }

    // Kept in step with poster_badges.dart in Moonfin-Core. Opacity fades the fill and the
    // border; the text stays solid so it stays readable.
    function labelBadgeCss(look, baseFont) {
        var alpha = look.opacity / 100;
        var luminance = labelLuminance(look.color);
        var background;
        var border = 'none';
        var text;

        if (look.style === 'glass') {
            background = labelRgba(look.color, 0.45 * alpha);
            border = '1px solid rgba(255, 255, 255, ' + 0.35 * alpha + ')';
            text = '#ffffff';
        } else if (look.style === 'outline') {
            background = 'rgba(0, 0, 0, ' + 0.55 * alpha + ')';
            border = '1.5px solid ' + labelRgba(look.color, alpha);
            text = luminance < 0.05 ? '#ffffff' : look.color;
        } else if (look.style === 'dark') {
            background = 'rgba(12, 12, 16, ' + 0.85 * alpha + ')';
            text = luminance < 0.05 ? '#ffffff' : look.color;
        } else if (look.style === 'light') {
            background = 'rgba(255, 255, 255, ' + 0.92 * alpha + ')';
            text = luminance > 0.4 ? '#111111' : look.color;
        } else {
            background = labelRgba(look.color, alpha);
            text = posterBadgeTextColor(look.color);
        }

        var scale = LABEL_SIZE_SCALE[look.size] || 1;
        var radius = look.shape === 'pill' ? '999px' : look.shape === 'square' ? '0' : 4 * scale + 'px';
        return 'background:' + background + ';border:' + border + ';color:' + (look.textColor || text)
            + ';font-size:' + baseFont * scale + 'px;padding:' + 2 * scale + 'px ' + (look.iconOnly ? 3 : 6) * scale + 'px;border-radius:' + radius + ';';
    }

    function labelChoiceName(key, value) {
        var found = LABEL_CHOICES[key].filter(function(choice) { return choice[0] === value; })[0];
        return found ? found[1] : value;
    }

    function labelOptionButtons(key, selected, withDefault) {
        var choices = withDefault ? [['', 'Default (' + labelChoiceName(key, posterBadgeDefaults[key]) + ')']].concat(LABEL_CHOICES[key]) : LABEL_CHOICES[key];
        return choices.map(function(choice) {
            var sample = '';
            if (key === 'Style' && choice[0]) {
                sample = '<span class="labelsStyleSwatch"><span class="labelsBadge" style="' + labelBadgeCss({ color: '#0284c7', style: choice[0], shape: 'rounded', size: 'medium', opacity: 100 }, 10) + '">4K</span></span>';
            }
            return '<button type="button" class="labelsOption" data-pick="' + key + '" data-value="' + esc(choice[0]) + '" aria-pressed="' + (choice[0] === selected) + '">' + sample + esc(choice[1]) + '</button>';
        }).join('');
    }

    function labelCornerButtons(selected) {
        return LABEL_CHOICES.Corner.map(function(choice) {
            return '<button type="button" data-pick="Corner" data-value="' + choice[0] + '" aria-pressed="' + (choice[0] === selected) + '" title="' + choice[1] + '" aria-label="' + choice[1] + '"></button>';
        }).join('');
    }

    function posterBadgeOptions(options, selected) {
        return options.map(function(option) {
            return '<option value="' + esc(option[0]) + '"' + (option[0] === selected ? ' selected' : '') + '>' + esc(option[1]) + '</option>';
        }).join('');
    }

    // US ratings carry no country code, so these say what happens to one that does.
    var LABEL_RATING_COUNTRY = [['keep', 'Keep it (GB-15)'], ['hide', 'Hide it (15)'], ['flag', 'Show its flag']];

    // The youngest age of each band, as PosterBadgeRating.AgeBands, with its name and
    // the colour it starts with.
    var LABEL_AGE_BANDS = [[0, 'All ages', '#16a34a', 'G'], [7, '7 to 11', '#65a30d', 'TV-Y7'], [12, '12 to 15', '#ca8a04', 'PG-13'], [16, '16 and 17', '#ea580c', 'R'], [18, '18 and over', '#dc2626', '18']];

    // What a rule draws on the page. The age rating label takes its text from each item,
    // so the page draws a sample one.
    function labelShown(rule) {
        var look = labelLook(rule);
        if (rule.Preset !== 'ageRating') {
            return { label: rule.Label.trim(), look: look };
        }

        // A US rating has no country code to keep, hide or swap for a flag, so the
        // sample is British. 15 falls in the 12 to 15 band.
        if (rule.AgeColors.length === LABEL_AGE_BANDS.length) {
            look.color = rule.AgeColors[2];
            look.icon = rule.AgeIcons[2] || look.icon;
        }
        var country = rule.RatingCountry || 'keep';
        if (country === 'flag') {
            look.icon = 'flag-gb';
        }
        return { label: country === 'keep' ? 'GB-15' : '15', look: look };
    }

    function labelPreset(id) {
        return posterBadgePresets.filter(function(preset) { return preset.id === id; })[0];
    }

    function labelSummary(rule) {
        var look = labelLook(rule);
        var preset = rule.Preset ? labelPreset(rule.Preset) : null;
        var groupName = preset ? (LABEL_PRESET_GROUPS.filter(function(group) { return group[0] === preset.group; })[0] || [])[1] : '';
        var parts = [
            rule.Preset ? 'Built-in' + (groupName ? ', ' + groupName.toLowerCase() : '') : rule.Conditions.length + (rule.Conditions.length === 1 ? ' condition' : ' conditions'),
            labelChoiceName('Corner', look.corner),
            labelChoiceName('Style', look.style),
            rule.UserIds.length ? rule.UserIds.length + (rule.UserIds.length === 1 ? ' user' : ' users') : 'Everyone',
            rule.Profiles.length ? rule.Profiles.map(function(profile) {
                return (LABEL_PROFILES.filter(function(p) { return p[0] === profile; })[0] || [profile, profile])[1];
            }).join(', ') : 'All devices'
        ];
        return parts.join(' · ');
    }

    function renderLabels(view) {
        renderLabelDefaults(view);
        renderLabelPresets(view);
        renderPosterBadgeRules(view);
        renderLabelPreview(view);
        if (labelTestItem) {
            scheduleLabelTest(view);
        }
    }

    function renderLabelDefaults(view) {
        ['Style', 'Shape', 'Size'].forEach(function(key) {
            var group = view.querySelector('[data-default="' + key + '"]');
            if (group) {
                group.innerHTML = labelOptionButtons(key, posterBadgeDefaults[key], false);
            }
        });

        var corner = view.querySelector('[data-default="Corner"]');
        if (corner) {
            corner.innerHTML = labelCornerButtons(posterBadgeDefaults.Corner);
        }

        var opacity = view.querySelector('#LabelsDefaultOpacity');
        if (opacity) {
            opacity.value = posterBadgeDefaults.Opacity;
            view.querySelector('#LabelsDefaultOpacityValue').textContent = posterBadgeDefaults.Opacity + '%';
        }

        var max = view.querySelector('#LabelsMaxPerCorner');
        if (max) {
            max.value = String(posterBadgeDefaults.MaxPerCorner);
        }
    }

    function renderLabelPresets(view) {
        var container = view.querySelector('#LabelsPresetGroups');
        if (!container || !posterBadgePresets.length) {
            return;
        }

        container.innerHTML = LABEL_PRESET_GROUPS.map(function(group) {
            var chips = posterBadgePresets.filter(function(preset) { return preset.group === group[0]; }).map(function(preset) {
                var rule = posterBadgeRules.filter(function(r) { return r.Preset === preset.id; })[0];
                var on = !!rule && rule.Enabled;
                var shown = rule ? labelShown(rule) : { label: preset.id === 'ageRating' ? 'PG-13' : preset.label, look: { color: preset.color, style: 'solid', shape: 'rounded', size: 'medium', opacity: 100 } };
                var look = shown.look;
                look.size = 'medium';
                return '<button type="button" class="labelsPreset" data-preset="' + esc(preset.id) + '" aria-pressed="' + on + '" aria-label="' + esc(preset.label) + '" title="' + esc(preset.description) + '">'
                    + labelBadgeHtml(look, shown.label, 10)
                    + '<svg viewBox="0 0 24 24" width="16" height="16" fill="currentColor" aria-hidden="true"><path d="M9 16.17L4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41z"/></svg>'
                    + '</button>';
            }).join('');
            return chips ? '<div class="labelsPresetGroup"><span class="labelsFieldName">' + group[1] + '</span><div class="labelsPresets">' + chips + '</div></div>' : '';
        }).join('');
    }

    function renderPosterBadgeRules(view) {
        var container = view.querySelector('#PosterBadgeRulesList');
        if (!container) {
            return;
        }

        if (posterBadgeRules.length === 0) {
            container.innerHTML = '<div class="homeLayoutEmpty">No labels yet. Switch on a built-in one above, or add your own.</div>';
            return;
        }

        container.innerHTML = posterBadgeRules.map(function(rule, ruleIndex) {
            var look = labelLook(rule);
            var preset = rule.Preset ? labelPreset(rule.Preset) : null;
            var when = rule.Preset
                ? '<p class="labelsLead" style="margin:4px 0 0;">' + esc(preset ? preset.description : 'A built-in label.') + '</p>'
                : rule.Conditions.map(function(condition, conditionIndex) {
                    var number = LABEL_NUMBER_FIELDS.indexOf(condition.Field) !== -1;
                    return '<div class="labelsCondition" data-condition="' + conditionIndex + '">'
                        + '<select class="homeCustomListInput" data-key="Match" aria-label="Which tracks">' + posterBadgeOptions(labelMatchChoices(condition.Field), condition.Match) + '</select>'
                        + '<select class="homeCustomListInput" data-key="Field" aria-label="Field">' + posterBadgeOptions(POSTER_BADGE_FIELDS, condition.Field) + '</select>'
                        + '<select class="homeCustomListInput" data-key="Operator" aria-label="Test">' + posterBadgeOptions(labelOperatorChoices(condition.Field, condition.Operator), condition.Operator) + '</select>'
                        + '<input type="text" class="homeCustomListInput" data-key="Value" aria-label="Value"' + (number ? ' inputmode="decimal"' : '') + ' value="' + esc(condition.Value) + '" />'
                        + '<button type="button" class="homeLayoutIconButton" data-action="removeCondition" title="Remove condition" aria-label="Remove condition"><svg viewBox="0 0 24 24" width="16" height="16" fill="currentColor" aria-hidden="true"><path d="M19 6.41L17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z"/></svg></button>'
                        + '</div>';
                }).join('') + '<button type="button" class="moonfinLinkButton" data-action="addCondition">+ Add condition</button>';

            var someUsers = rule._someUsers || rule.UserIds.length > 0;
            var users = '<div class="labelsInline">'
                + '<button type="button" class="labelsOption" data-action="allUsers" aria-pressed="' + !someUsers + '">Everyone</button>'
                + '<button type="button" class="labelsOption" data-action="someUsers" aria-pressed="' + someUsers + '">Only some users</button>'
                + '</div>'
                + (someUsers ? labelUserPicker(rule) : '');

            var devices = '<button type="button" class="labelsOption" data-action="allProfiles" aria-pressed="' + (rule.Profiles.length === 0) + '">All devices</button>'
                + LABEL_PROFILES.map(function(profile) {
                    return '<button type="button" class="labelsOption" data-profile="' + profile[0] + '" aria-pressed="' + (rule.Profiles.indexOf(profile[0]) !== -1) + '">' + profile[1] + '</button>';
                }).join('');

            var opacityDefault = rule.Opacity === null || rule.Opacity === undefined;

            return '<div class="labelsRule moonfinOrderRow' + (rule._open ? ' is-open' : '') + (rule.Enabled ? '' : ' is-off') + '" data-rule="' + ruleIndex + '">'
                + '<div class="labelsRuleHead">' + DRAG_GRIP
                + '<span class="labelsRuleBadge">' + labelBadgeHtml(labelShown(rule).look, labelShown(rule).label, 11) + '</span>'
                + '<button type="button" class="labelsRuleToggle" data-action="toggleOpen" aria-expanded="' + !!rule._open + '">'
                + '<span class="labelsRuleName">' + esc(labelRuleName(rule)) + '</span>'
                + '<span class="labelsRuleSummary">' + esc(labelSummary(rule)) + '</span>'
                + '</button>'
                + '<span class="labelsRuleActions">'
                + '<label class="labelsSwitch" title="On"><input type="checkbox" data-key="Enabled"' + (rule.Enabled ? ' checked' : '') + ' aria-label="On" /><span aria-hidden="true"></span></label>'
                + ROW_ARROWS
                + '<button type="button" class="homeLayoutIconButton" data-action="removeRule" title="Delete label" aria-label="Delete label"><svg viewBox="0 0 24 24" width="16" height="16" fill="currentColor" aria-hidden="true"><path d="M6 19c0 1.1.9 2 2 2h8c1.1 0 2-.9 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z"/></svg></button>'
                + '</span>'
                + '</div>'
                + '<div class="labelsRuleBody">'
                + '<h4>Shows when</h4>' + when
                + '<h4>Look</h4>'
                + (rule.Preset === 'ageRating'
                    ? '<div class="labelsField"><span class="labelsFieldName">Country code</span><div class="labelsStyles" role="group" aria-label="Country code">'
                        + LABEL_RATING_COUNTRY.map(function(choice) {
                            return '<button type="button" class="labelsOption" data-pick="RatingCountry" data-value="' + choice[0] + '" aria-pressed="' + ((rule.RatingCountry || 'keep') === choice[0]) + '">' + esc(choice[1]) + '</button>';
                        }).join('')
                        + '<span class="fieldDescription" style="margin:0;">Only for ratings stored with a country code, such as GB-15. US ratings such as PG-13 have none and show as they are, with the icon below.</span>'
                        + '</div></div>'
                    : '')
                + '<div class="labelsField"><span class="labelsFieldName">' + (rule.Preset === 'ageRating' ? 'Colour' : 'Text and colour') + '</span><div class="labelsInline">'
                + (rule.Preset === 'ageRating' ? '' : '<input type="text" class="homeCustomListInput" data-key="Label" maxlength="16" aria-label="Text" value="' + esc(rule.Label) + '" />')
                + '<input type="color" class="labelsColor" data-key="Color" aria-label="Colour" title="Colour" value="' + esc(rule.Color) + '" />'
                + '<select class="homeCustomListInput" data-key="TextColorMode" aria-label="Text colour"><option value=""' + (rule.TextColor ? '' : ' selected') + '>Text colour: automatic</option><option value="custom"' + (rule.TextColor ? ' selected' : '') + '>Text colour: custom</option></select>'
                + (rule.TextColor ? '<input type="color" class="labelsColor" data-key="TextColor" aria-label="Text colour" title="Text colour" value="' + esc(rule.TextColor) + '" />' : '')
                + '</div></div>'
                + '<div class="labelsField"><span class="labelsFieldName">Icon</span><div class="labelsStyles" role="group" aria-label="Icon">'
                + '<button type="button" class="labelsOption" data-pick="Icon" data-value="" aria-pressed="' + !rule.Icon + '">None</button>'
                + LABEL_ICONS.map(function(icon) {
                    return '<button type="button" class="labelsOption is-icon" data-pick="Icon" data-value="' + icon[0] + '" aria-pressed="' + (rule.Icon === icon[0]) + '" title="' + icon[1] + '" aria-label="' + icon[1] + '">' + labelIconSvg(icon[0]) + '</button>';
                }).join('')
                + '</div></div>'
                + '<div class="labelsField"><label class="labelsFieldName" for="LabelFlag' + ruleIndex + '">Flag</label><div class="labelsInline">'
                + '<select class="homeCustomListInput" id="LabelFlag' + ruleIndex + '" data-key="IconFlag">'
                + '<option value="">None</option>'
                + LABEL_FLAGS.map(function(flag) {
                    return '<option value="flag-' + flag[0] + '"' + (rule.Icon === 'flag-' + flag[0] ? ' selected' : '') + '>' + esc(flag[1]) + '</option>';
                }).join('')
                + '</select>'
                + '<span class="fieldDescription" style="margin:0;">Takes the place of the icon.</span>'
                + '</div></div>'
                + (rule.Preset === 'ageRating' ? labelAgeColorsField(rule) : '')
                + '<div class="labelsField"><span class="labelsFieldName">Style</span><div class="labelsStyles">' + labelOptionButtons('Style', rule.Style, true) + '</div></div>'
                + '<div class="labelsField"><span class="labelsFieldName">Shape</span><div class="labelsStyles">' + labelOptionButtons('Shape', rule.Shape, true) + '</div></div>'
                + '<div class="labelsField"><span class="labelsFieldName">Size</span><div class="labelsStyles">' + labelOptionButtons('Size', rule.Size, true) + '</div></div>'
                + '<div class="labelsField"><span class="labelsFieldName">Corner</span><div class="labelsInline">'
                + '<button type="button" class="labelsOption" data-pick="Corner" data-value="" aria-pressed="' + !rule.Corner + '">Default (' + esc(labelChoiceName('Corner', posterBadgeDefaults.Corner)) + ')</button>'
                + '<div class="labelsCornerPicker">' + labelCornerButtons(rule.Corner) + '</div>'
                + '</div></div>'
                + '<div class="labelsField"><span class="labelsFieldName">Opacity</span><div class="labelsInline">'
                + '<button type="button" class="labelsOption" data-action="defaultOpacity" aria-pressed="' + opacityDefault + '">Default (' + posterBadgeDefaults.Opacity + '%)</button>'
                + '<span class="labelsRange"><input type="range" min="10" max="100" step="5" data-key="Opacity" aria-label="Opacity" value="' + look.opacity + '" /><span class="labelsRangeValue">' + look.opacity + '%</span></span>'
                + '</div></div>'
                + '<h4>Who sees it</h4>'
                + '<div class="labelsField is-top"><span class="labelsFieldName">Users</span><div>' + users + '</div></div>'
                + '<div class="labelsField"><span class="labelsFieldName">Devices</span><div class="labelsStyles">' + devices + '</div></div>'
                + '</div>'
                + '</div>';
        }).join('');
    }

    function labelAgeColorsField(rule) {
        var byAge = rule.AgeColors.length === LABEL_AGE_BANDS.length;
        var icons = [['', 'Label\'s icon']].concat(LABEL_ICONS);
        return '<div class="labelsField is-top"><span class="labelsFieldName">By age</span><div>'
            + '<div class="labelsInline">'
            + '<button type="button" class="labelsOption" data-action="oneColor" aria-pressed="' + !byAge + '">Same for every age</button>'
            + '<button type="button" class="labelsOption" data-action="ageColors" aria-pressed="' + byAge + '">A colour and icon per age</button>'
            + '</div>'
            + (byAge
                ? LABEL_AGE_BANDS.map(function(band, i) {
                    return '<div class="labelsInline" data-age-row style="margin-top:' + (i ? 8 : 12) + 'px;">'
                        + '<span style="min-width:96px;">' + band[1] + '</span>'
                        + '<input type="color" class="labelsColor" data-key="AgeColor" data-band="' + i + '" aria-label="' + band[1] + ', colour" title="Colour" value="' + esc(rule.AgeColors[i]) + '" />'
                        + '<select class="homeCustomListInput" data-key="AgeIcon" data-band="' + i + '" aria-label="' + band[1] + ', icon">' + posterBadgeOptions(icons, rule.AgeIcons[i] || '') + '</select>'
                        + '<span class="labelsAgeSample">' + labelAgeSample(rule, i) + '</span>'
                        + '</div>';
                }).join('')
                    + '<span class="fieldDescription" style="display:block;margin:8px 0 0;">A rating with no known age keeps the colour and icon above, and a country flag takes the icon\'s place. Jellyfin knows the age of most ratings, R or TV-MA included; Emby and Plex only of those with a number, such as PG-13.</span>'
                : '')
            + '</div></div>';
    }

    // One band's label as the apps draw it, with that band's US example.
    function labelAgeSample(rule, i) {
        var look = labelLook(rule);
        look.color = rule.AgeColors[i];
        look.icon = rule.AgeIcons[i] || look.icon;
        look.size = 'medium';
        return labelBadgeHtml(look, LABEL_AGE_BANDS[i][3], 10);
    }

    // A list rather than a button per user, so a server with many users stays readable.
    function labelUserPicker(rule) {
        var filter = (rule._userFilter || '').toLowerCase();
        return '<div class="labelsUserPicker">'
            + (labelUsers.length > 8 ? '<input type="search" class="homeCustomListInput labelsUserFilter" data-user-filter placeholder="Find a user" aria-label="Find a user" value="' + esc(rule._userFilter || '') + '" />' : '')
            + '<div class="labelsUserList" role="group" aria-label="Users who see this label">'
            + labelUsers.map(function(user) {
                var hidden = filter && user.Name.toLowerCase().indexOf(filter) === -1;
                return '<label class="labelsUserRow"' + (hidden ? ' hidden' : '') + '>'
                    + '<input type="checkbox" data-user-check="' + esc(user.Id) + '"' + (rule.UserIds.indexOf(user.Id) !== -1 ? ' checked' : '') + ' />'
                    + '<span>' + esc(user.Name) + '</span></label>';
            }).join('')
            + '</div>'
            + '<div class="labelsUserCount' + (rule.UserIds.length ? '' : ' is-warning') + '" aria-live="polite">' + esc(labelUserCount(rule)) + '</div>'
            + '</div>';
    }

    function labelUserCount(rule) {
        if (!rule.UserIds.length) {
            return 'Tick at least one user, or the label shows to everyone.';
        }

        return rule.UserIds.length + ' of ' + labelUsers.length + ' selected';
    }

    function renderLabelPreview(view) {
        var poster = view.querySelector('#LabelsPoster');
        if (!poster) {
            return;
        }

        drawLabelCorners(poster, posterBadgeRules.filter(function(rule) { return rule.Enabled; }).map(function(rule) {
            return labelShown(rule);
        }));
    }

    // Stacks labels in their corners, once per text and as many per corner as the apps draw.
    function drawLabelCorners(poster, entries) {
        var corners = {};
        var shown = Object.create(null);
        entries.forEach(function(entry) {
            // An icon alone is a label too, keyed by its icon.
            var key = entry.label ? entry.label.toLowerCase() : (entry.look.icon ? 'icon:' + entry.look.icon : '');
            if (!key || shown[key]) {
                return;
            }

            shown[key] = true;
            corners[entry.look.corner] = corners[entry.look.corner] || [];
            if (corners[entry.look.corner].length < posterBadgeDefaults.MaxPerCorner) {
                corners[entry.look.corner].push(labelBadgeHtml(entry.look, entry.label, 10.5));
            }
        });

        Array.prototype.forEach.call(poster.querySelectorAll('.labelsCorner'), function(corner) {
            corner.innerHTML = (corners[corner.getAttribute('data-corner')] || []).join('');
        });
    }

    function setLabelPosterArt(poster, item) {
        if (!poster || !item) {
            return;
        }

        // An episode's own image is wide, so the poster uses its series'.
        var imageId = item.Type === 'Episode' && item.SeriesId ? item.SeriesId : item.Id;
        poster.style.backgroundImage = 'url("' + ApiClient.getImageUrl(imageId, { type: 'Primary', maxWidth: 400 }) + '")';
        poster.classList.add('has-art');
        poster.setAttribute('aria-label', item.Name);
    }

    function loadLabelPreviewPoster(view) {
        if (!ApiClient.getItems) {
            return;
        }

        ApiClient.getItems(ApiClient.getCurrentUserId(), {
            IncludeItemTypes: 'Movie',
            Recursive: true,
            SortBy: 'Random',
            ImageTypes: 'Primary',
            Limit: 1
        }).then(function(result) {
            var item = result && result.Items && result.Items[0];
            if (!item) {
                return;
            }

            labelPreviewItem = { Id: item.Id, Name: item.Name, Type: item.Type };
            setLabelPosterArt(view.querySelector('#LabelsPoster'), labelPreviewItem);
            renderLabelTestReport(view);
        }).catch(function() {});
    }

    function startLabelTest(view, item) {
        labelTestItem = item;
        labelTestResult = null;
        labelTestError = '';
        renderLabelTestReport(view);
        runLabelTest(view);
    }

    function stopLabelTest(view) {
        labelTestItem = null;
        labelTestResult = null;
        labelTestError = '';
        renderLabelTestReport(view);
    }

    // Edits come one key at a time, so the test waits for a pause.
    function scheduleLabelTest(view) {
        clearTimeout(labelTestTimer);
        labelTestTimer = setTimeout(function() { runLabelTest(view); }, 400);
    }

    function runLabelTest(view) {
        var item = labelTestItem;
        if (!item) {
            return;
        }

        ApiClient.ajax({
            type: 'POST',
            url: ApiClient.getUrl('Moonfin/PosterBadges/Test'),
            data: JSON.stringify({ ItemId: item.Id, Rules: getPosterBadgeRules(), Defaults: getPosterBadgeDefaults() }),
            contentType: 'application/json',
            dataType: 'json'
        }).then(function(result) {
            // Another file may have been picked while this one was asked about.
            if (labelTestItem !== item) {
                return;
            }

            labelTestResult = result;
            labelTestError = '';
            renderLabelTestReport(view);
        }).catch(function() {
            if (labelTestItem !== item) {
                return;
            }

            labelTestResult = null;
            labelTestError = 'This file could not be tested. Restart the server after updating Moonbase, then try again.';
            renderLabelTestReport(view);
        });
    }

    function labelTrackText(track) {
        var parts = [track.Language, track.Title, track.Codec, track.Profile];
        if (track.Channels) {
            parts.push(track.Channels + ' ch');
        }
        if (track.Width && track.Height) {
            parts.push(track.Width + 'x' + track.Height);
        }
        parts.push(track.VideoRangeType || track.VideoRange || track.ExtendedVideoType);
        if (track.IsForced === 'True') {
            parts.push('forced');
        }
        return track.Type + ': ' + parts.filter(function(part) { return part; }).join(' \u00b7 ');
    }

    // The tested file's own poster, the labels it matches, and its tracks.
    function renderLabelTestReport(view) {
        var usePreview = view.querySelector('#LabelsTestUsePreview');
        if (usePreview) {
            usePreview.hidden = !labelPreviewItem || (labelTestItem && labelTestItem.Id === labelPreviewItem.Id);
        }

        var report = view.querySelector('#LabelsTestReport');
        if (!report) {
            return;
        }

        if (!labelTestItem) {
            report.innerHTML = '';
            return;
        }

        var head = '<div class="labelsReportHead"><strong>' + esc(labelTestItem.Name) + '</strong>'
            + '<button type="button" class="moonfinLinkButton" data-label-test="clear">Clear</button></div>';
        var poster = '<div class="labelsPoster" id="LabelsTestPoster">'
            + '<div class="labelsCorner" data-corner="topLeft"></div><div class="labelsCorner" data-corner="topRight"></div>'
            + '<div class="labelsCorner" data-corner="bottomLeft"></div><div class="labelsCorner" data-corner="bottomRight"></div></div>';

        var body;
        if (labelTestError) {
            body = '<div class="labelsReportWhy">' + esc(labelTestError) + '</div>';
        } else if (!labelTestResult) {
            body = '<div class="labelsReportWhy">Testing&hellip;</div>';
        } else {
            var badges = labelTestResult.badges || [];
            var tracks = labelTestResult.tracks || [];
            body = '<div class="labelsMatch"><span class="labelsMatchName">Match</span>'
                + (badges.length
                    ? '<div class="labelsMatchList">' + badges.map(function(badge) {
                        return labelBadgeHtml(labelTestLook(badge), badge.label, 10);
                    }).join('') + '</div>'
                    : '<span class="labelsReportWhy">No label matches this item.</span>')
                + '</div>'
                + '<div class="labelsTrack">Age rating: ' + esc(labelTestResult.rating ? labelTestResult.rating + (labelTestResult.age != null ? ', age ' + labelTestResult.age : ', age unknown') : 'none') + '</div>'
                + '<details><summary>Tracks in this file (' + tracks.length + ')</summary>'
                + '<div class="labelsTrack">' + esc(labelTestResult.path || '') + '</div>'
                + tracks.map(function(track) { return '<div class="labelsTrack">' + esc(labelTrackText(track)) + '</div>'; }).join('')
                + '</details>';
        }

        // The fold stays open across reruns while rules are edited.
        var wasOpen = report.querySelector('details') && report.querySelector('details').open;
        report.innerHTML = head + poster + body;
        if (wasOpen && report.querySelector('details')) {
            report.querySelector('details').open = true;
        }

        var testPoster = report.querySelector('#LabelsTestPoster');
        setLabelPosterArt(testPoster, labelTestItem);
        if (labelTestResult) {
            drawLabelCorners(testPoster, (labelTestResult.badges || []).map(function(badge) {
                return { label: badge.label, look: labelTestLook(badge) };
            }));
        }
    }

    // The server sends each label with its look already worked out.
    function labelTestLook(badge) {
        return { color: badge.color, textColor: badge.textColor, style: badge.style, shape: badge.shape, size: badge.size, corner: badge.corner, opacity: badge.opacity, icon: badge.icon };
    }

    function searchLabelTestItems(view) {
        var input = view.querySelector('#LabelsTestSearch');
        var list = view.querySelector('#LabelsTestResults');
        var term = input.value.trim();
        if (term.length < 2 || !ApiClient.getItems) {
            list.hidden = true;
            list.innerHTML = '';
            return;
        }

        ApiClient.getItems(ApiClient.getCurrentUserId(), {
            SearchTerm: term,
            IncludeItemTypes: 'Movie,Episode,Series',
            Recursive: true,
            Limit: 8
        }).then(function(result) {
            // The text may have changed while this was asked.
            if (input.value.trim() !== term) {
                return;
            }

            var items = (result && result.Items) || [];
            list.innerHTML = items.length
                ? items.map(function(item) {
                    var detail = item.Type === 'Episode'
                        ? [item.SeriesName, item.ParentIndexNumber != null && item.IndexNumber != null ? 'S' + item.ParentIndexNumber + 'E' + item.IndexNumber : ''].filter(Boolean).join(' \u00b7 ')
                        : (item.ProductionYear ? String(item.ProductionYear) : '');
                    return '<button type="button" class="labelsTestResult" data-test-id="' + esc(item.Id) + '" data-test-name="' + esc(item.Name) + '" data-test-type="' + esc(item.Type) + '" data-test-series="' + esc(item.SeriesId || '') + '">'
                        + '<span>' + esc(item.Name) + '</span>' + (detail ? '<small>' + esc(detail) + '</small>' : '') + '</button>';
                }).join('')
                : '<div class="homeLayoutEmpty">Nothing found.</div>';
            list.hidden = false;
        }).catch(function() {});
    }

    function loadLabelSources(view) {
        ApiClient.ajax({ type: 'GET', url: ApiClient.getUrl('Moonfin/PosterBadges/Presets'), dataType: 'json' }).then(function(presets) {
            posterBadgePresets = presets || [];
            renderLabels(view);
        }).catch(function() {
            var container = view.querySelector('#LabelsPresetGroups');
            if (container) {
                container.innerHTML = '<div class="homeLayoutEmpty">The built-in labels could not be loaded. Restart the server after updating Moonbase, then reload this page.</div>';
            }
        });

        if (ApiClient.getUsers) {
            ApiClient.getUsers().then(function(users) {
                labelUsers = (users || []).map(function(user) { return { Id: labelUserId(user.Id), Name: user.Name }; });
                renderPosterBadgeRules(view);
            }).catch(function() {});
        }

        loadLabelPreviewPoster(view);
    }

    function newLabelRule(fields) {
        var rule = { Label: '', Icon: '', Color: POSTER_BADGE_DEFAULT_COLOR, TextColor: '', Enabled: true, Preset: '', RatingCountry: '', AgeColors: [], AgeIcons: [], Style: '', Shape: '', Size: '', Corner: '', Opacity: null, UserIds: [], Profiles: [], Conditions: [] };
        Object.keys(fields).forEach(function(key) { rule[key] = fields[key]; });
        return rule;
    }

    function updatePosterBadgeField(view, target) {
        var key = target.getAttribute('data-key');
        var ruleElement = target.closest('[data-rule]');
        if (!key || !ruleElement) {
            return;
        }

        var rule = posterBadgeRules[Number(ruleElement.getAttribute('data-rule'))];
        var conditionElement = target.closest('[data-condition]');
        var owner = conditionElement ? rule.Conditions[Number(conditionElement.getAttribute('data-condition'))] : rule;

        if (key === 'AgeColor' || key === 'AgeIcon') {
            var band = Number(target.getAttribute('data-band'));
            (key === 'AgeColor' ? rule.AgeColors : rule.AgeIcons)[band] = target.value;
            target.closest('[data-age-row]').querySelector('.labelsAgeSample').innerHTML = labelAgeSample(rule, band);
            renderLabelPresets(view);
            renderLabelPreview(view);
            var badgeShown = labelShown(rule);
            ruleElement.querySelector('.labelsRuleBadge').innerHTML = labelBadgeHtml(badgeShown.look, badgeShown.label, 11);
            if (labelTestItem) {
                scheduleLabelTest(view);
            }
            return;
        }

        // A flag and an icon share one place, so picking either replaces the other.
        if (key === 'IconFlag') {
            rule.Icon = target.value || (labelFlag(rule.Icon) ? '' : rule.Icon);
            renderLabels(view);
            return;
        }

        if (key === 'TextColorMode') {
            rule.TextColor = target.value === 'custom' ? posterBadgeTextColor(rule.Color) : '';
            renderLabels(view);
            return;
        }

        // Another field can bring other tests and track choices, so the row redraws and
        // the focus goes back to the same control.
        if (conditionElement && key === 'Field' && owner.Field !== target.value) {
            owner.Field = target.value;
            normalizeLabelCondition(owner, true);
            renderPosterBadgeRules(view);
            var again = view.querySelector('#PosterBadgeRulesList [data-rule="' + ruleElement.getAttribute('data-rule') + '"] [data-condition="' + conditionElement.getAttribute('data-condition') + '"] [data-key="Field"]');
            if (again) {
                again.focus();
            }
            if (labelTestItem) {
                scheduleLabelTest(view);
            }
            return;
        }

        if (key === 'Opacity') {
            rule.Opacity = Number(target.value);
            target.nextElementSibling.textContent = rule.Opacity + '%';
            var defaultButton = ruleElement.querySelector('[data-action="defaultOpacity"]');
            defaultButton.setAttribute('aria-pressed', 'false');
        } else {
            owner[key] = target.type === 'checkbox' ? target.checked : target.value;
        }

        if (key === 'Enabled') {
            ruleElement.classList.toggle('is-off', !rule.Enabled);
            renderLabelPresets(view);
        }

        // Typing keeps the focus in place, so only the parts showing the label redraw.
        if (!conditionElement) {
            var shown = labelShown(rule);
            ruleElement.querySelector('.labelsRuleBadge').innerHTML = labelBadgeHtml(shown.look, shown.label, 11);
            ruleElement.querySelector('.labelsRuleName').textContent = labelRuleName(rule);
            if (rule.Preset) {
                renderLabelPresets(view);
            }
            renderLabelPreview(view);
        }

        if (labelTestItem) {
            scheduleLabelTest(view);
        }
    }

    function bindPosterBadgeEditor(view) {
        var page = view;
        var container = view.querySelector('#PosterBadgeRulesList');
        var addButton = view.querySelector('#PosterBadgeAddRuleBtn');
        if (!page || !container || !addButton || container.dataset.bound) {
            return;
        }

        container.dataset.bound = 'true';

        Array.prototype.forEach.call(page.querySelectorAll('[data-labels-tab]'), function(tab) {
            tab.addEventListener('click', function() {
                var name = tab.getAttribute('data-labels-tab');
                Array.prototype.forEach.call(page.querySelectorAll('[data-labels-tab]'), function(other) {
                    var active = other === tab;
                    other.classList.toggle('is-active', active);
                    other.setAttribute('aria-selected', String(active));
                });
                Array.prototype.forEach.call(page.querySelectorAll('[data-labels-panel]'), function(panel) {
                    panel.classList.toggle('is-active', panel.getAttribute('data-labels-panel') === name);
                });
            });
        });

        addButton.addEventListener('click', function() {
            posterBadgeRules.forEach(function(rule) { rule._open = false; });
            posterBadgeRules.push(newLabelRule({ Conditions: [newPosterBadgeCondition()], _open: true }));
            renderLabels(view);
            var input = container.querySelector('.labelsRule:last-child [data-key="Label"]');
            if (input) {
                input.focus();
            }
        });

        page.querySelector('#LabelsDefaultOpacity').addEventListener('input', function(e) {
            posterBadgeDefaults.Opacity = Number(e.target.value);
            view.querySelector('#LabelsDefaultOpacityValue').textContent = posterBadgeDefaults.Opacity + '%';
            renderLabelPresets(view);
            renderPosterBadgeRules(view);
            renderLabelPreview(view);
            if (labelTestItem) {
                scheduleLabelTest(view);
            }
        });

        page.querySelector('#LabelsMaxPerCorner').addEventListener('change', function(e) {
            posterBadgeDefaults.MaxPerCorner = Number(e.target.value);
            renderLabelPreview(view);
            if (labelTestItem) {
                scheduleLabelTest(view);
            }
        });

        Array.prototype.forEach.call(page.querySelectorAll('[data-default]'), function(group) {
            group.addEventListener('click', function(e) {
                var button = e.target.closest('[data-pick]');
                if (button) {
                    posterBadgeDefaults[button.getAttribute('data-pick')] = button.getAttribute('data-value');
                    renderLabels(view);
                }
            });
        });

        page.querySelector('#LabelsPresetGroups').addEventListener('click', function(e) {
            var chip = e.target.closest('[data-preset]');
            if (!chip) {
                return;
            }

            var id = chip.getAttribute('data-preset');
            var index = -1;
            posterBadgeRules.forEach(function(rule, i) { if (rule.Preset === id) { index = i; } });

            if (index === -1) {
                var preset = labelPreset(id);
                posterBadgeRules.push(newLabelRule({ Preset: id, Label: preset.label, Color: labelHex(preset.color, POSTER_BADGE_DEFAULT_COLOR) }));
            } else {
                // Switched off rather than deleted, so its look and its users and devices
                // are still there when it comes back.
                posterBadgeRules[index].Enabled = !posterBadgeRules[index].Enabled;
            }

            renderLabels(view);
            var again = page.querySelector('#LabelsPresetGroups [data-preset="' + id + '"]');
            if (again) {
                again.focus();
            }
        });

        page.querySelector('#LabelsPreviewShuffle').addEventListener('click', function() { loadLabelPreviewPoster(view); });

        page.querySelector('#LabelsTestUsePreview').addEventListener('click', function() {
            if (labelPreviewItem) {
                startLabelTest(view, labelPreviewItem);
            }
        });

        page.querySelector('#LabelsTestReport').addEventListener('click', function(e) {
            if (e.target.closest('[data-label-test="clear"]')) {
                stopLabelTest(view);
            }
        });

        page.querySelector('#LabelsTestSearch').addEventListener('input', function() {
            clearTimeout(labelSearchTimer);
            labelSearchTimer = setTimeout(function() { searchLabelTestItems(view); }, 250);
        });

        page.querySelector('#LabelsTestResults').addEventListener('click', function(e) {
            var button = e.target.closest('[data-test-id]');
            if (!button) {
                return;
            }

            var list = page.querySelector('#LabelsTestResults');
            list.hidden = true;
            list.innerHTML = '';
            page.querySelector('#LabelsTestSearch').value = '';
            startLabelTest(view, {
                Id: button.getAttribute('data-test-id'),
                Name: button.getAttribute('data-test-name'),
                Type: button.getAttribute('data-test-type'),
                SeriesId: button.getAttribute('data-test-series')
            });
        });

        bindRowOrder(container, function(from, to) {
            posterBadgeRules.splice(to, 0, posterBadgeRules.splice(from, 1)[0]);
            renderLabels(view);
        });

        // Edits update the rule in place rather than redrawing, so the field keeps its focus.
        container.addEventListener('input', function(e) {
            if (e.target.hasAttribute('data-user-filter')) {
                var rule = posterBadgeRules[Number(e.target.closest('[data-rule]').getAttribute('data-rule'))];
                rule._userFilter = e.target.value;
                var filter = rule._userFilter.toLowerCase();
                Array.prototype.forEach.call(e.target.closest('.labelsUserPicker').querySelectorAll('.labelsUserRow'), function(row) {
                    row.hidden = !!filter && row.textContent.toLowerCase().indexOf(filter) === -1;
                });
                return;
            }

            updatePosterBadgeField(view, e.target);
        });
        container.addEventListener('change', function(e) {
            var userId = e.target.getAttribute('data-user-check');
            if (userId) {
                var ruleElement = e.target.closest('[data-rule]');
                var rule = posterBadgeRules[Number(ruleElement.getAttribute('data-rule'))];
                var at = rule.UserIds.indexOf(userId);
                if (e.target.checked && at === -1) {
                    rule.UserIds.push(userId);
                } else if (!e.target.checked && at !== -1) {
                    rule.UserIds.splice(at, 1);
                }

                var count = ruleElement.querySelector('.labelsUserCount');
                count.textContent = labelUserCount(rule);
                count.classList.toggle('is-warning', !rule.UserIds.length);
                ruleElement.querySelector('.labelsRuleSummary').textContent = labelSummary(rule);
                return;
            }

            updatePosterBadgeField(view, e.target);
            // The summary line only redraws once a pick is final.
            if (e.target.getAttribute('data-key') === 'Opacity') {
                renderLabelPresets(view);
            }
        });

        container.addEventListener('click', function(e) {
            var button = e.target.closest('[data-action], [data-pick], [data-profile]');
            if (!button) {
                return;
            }

            var ruleIndex = Number(button.closest('[data-rule]').getAttribute('data-rule'));
            var rule = posterBadgeRules[ruleIndex];
            var action = button.getAttribute('data-action');

            if (button.hasAttribute('data-pick')) {
                rule[button.getAttribute('data-pick')] = button.getAttribute('data-value');
            } else if (button.hasAttribute('data-profile')) {
                var profile = button.getAttribute('data-profile');
                var at = rule.Profiles.indexOf(profile);
                if (at === -1) {
                    rule.Profiles.push(profile);
                } else {
                    rule.Profiles.splice(at, 1);
                }
            } else if (action === 'allUsers') {
                rule.UserIds = [];
                rule._someUsers = false;
            } else if (action === 'someUsers') {
                rule._someUsers = true;
            } else if (action === 'allProfiles') {
                rule.Profiles = [];
            } else if (action === 'defaultOpacity') {
                rule.Opacity = null;
            } else if (action === 'toggleOpen') {
                rule._open = !rule._open;
            } else if (action === 'removeRule') {
                posterBadgeRules.splice(ruleIndex, 1);
            } else if (action === 'addCondition') {
                rule.Conditions.push(newPosterBadgeCondition());
            } else if (action === 'removeCondition') {
                rule.Conditions.splice(Number(button.closest('[data-condition]').getAttribute('data-condition')), 1);
            } else if (action === 'oneColor') {
                rule.AgeColors = [];
            } else if (action === 'ageColors' && rule.AgeColors.length !== LABEL_AGE_BANDS.length) {
                rule.AgeColors = LABEL_AGE_BANDS.map(function(band) { return band[2]; });
                rule.AgeIcons = LABEL_AGE_BANDS.map(function() { return ''; });
            } else {
                return;
            }

            renderLabels(view);
        });

        loadLabelSources(view);
    }

    function renderMessagesList(view, items) {
        var container = view.querySelector('#MessagesList');
        if (!container) return;

        if (!items || items.length === 0) {
            container.innerHTML = '<div style="padding:8px;opacity:0.6;font-size:0.9em;">No messages yet.</div>';
            return;
        }

        var now = new Date();
        var html = '';

        items.forEach(function (item) {
            var id = item.Id || item.id || '';
            var title = item.Title || item.title || '';
            var body = item.Body || item.body || '';
            var pick = item.Color || item.color || 'white';
            var delivery = item.Delivery || item.delivery || 'inbox';
            var audience = item.Audience || item.audience || 'all';
            var start = item.StartUtc || item.startUtc;
            var end = item.EndUtc || item.endUtc;
            var targets = item.TargetUserIds || item.targetUserIds || [];
            var color = moonfinMessageColors[pick] || moonfinMessageColors.white;

            var state = 'Showing now';
            if (start && new Date(start) > now) {
                state = 'Starts ' + formatMessageDate(start);
            } else if (end && new Date(end) <= now) {
                state = 'Expired';
            } else if (end) {
                state = 'Until ' + formatMessageDate(end);
            }

            var who = audience === 'admins'
                ? 'Admins only'
                : audience === 'users'
                    ? targets.length + (targets.length === 1 ? ' user' : ' users')
                    : 'Everyone';

            html += '<div class="moonfinOrderRow" style="display:flex;align-items:flex-start;gap:10px;padding:8px;border:1px solid rgba(128,128,128,0.3);border-left:3px solid ' + color + ';border-radius:4px;margin-bottom:6px;">' + DRAG_GRIP +
                '<div style="flex:1;min-width:0;">' +
                '<div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap;">' +
                '<strong style="font-size:0.95em;color:' + color + ';">' + esc(title || '(no title)') + '</strong>' +
                '</div>' +
                '<div style="font-size:0.82em;opacity:0.8;margin-top:4px;white-space:pre-wrap;">' + esc(body.length > 160 ? body.slice(0, 160) + '…' : body) + '</div>' +
                '<div style="font-size:0.78em;opacity:0.6;margin-top:4px;">' +
                esc(state) + ' • ' + esc(who) + ' • ' + esc(moonfinDeliveryLabels[delivery] || delivery) +
                '</div>' +
                '</div>' +
                '<div style="display:flex;flex-direction:column;gap:2px;">' +
                ROW_ARROWS +
                '</div>' +
                '<button type="button" class="moonfinMessageEditBtn" data-message-id="' + esc(id) + '" title="Edit message" style="background:none;border:1px solid rgba(128,128,128,0.5);border-radius:4px;padding:2px 8px;cursor:pointer;line-height:1.1;">Edit</button>' +
                '<button type="button" class="moonfinMessageDeleteBtn" data-message-id="' + esc(id) + '" title="Delete message" style="background:none;border:1px solid rgba(239,68,68,0.6);color:#ef4444;border-radius:4px;padding:2px 8px;cursor:pointer;line-height:1.1;">&#x2715;</button>' +
                '</div>';
        });

        container.innerHTML = html;
    }

    function loadMessagesList(view) {
        var container = view.querySelector('#MessagesList');
        if (!container) return;

        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        container.innerHTML = '<div style="padding:8px;opacity:0.6;font-size:0.9em;">Loading messages...</div>';

        fetch(serverUrl + '/Moonfin/Admin/Messages', { method: 'GET', headers: moonfinAuthHeaders() })
            .then(parseJsonResponse)
            .then(function (payload) {
                var items = payload.items || payload.Items || [];
                view.__moonfinMessagesCache = items;
                renderMessagesList(view, items);
            })
            .catch(function (error) {
                container.innerHTML = '<div style="padding:8px;color:#d9534f;font-size:0.9em;">' +
                    esc((error && error.message) ? error.message : 'Failed to load messages.') + '</div>';
            });
    }

    function setAdminTabVisible(view, tabId, visible) {
        var navItem = view.querySelector('.moonfinNavItem[data-tab="' + tabId + '"]');
        navItem.hidden = !visible;
        if (!visible && navItem.classList.contains('is-active')) {
            view.querySelector('.moonfinNavItem[data-tab="defaults"]').click();
        }
    }

    function updateDownloadsTabVisibility(view) {
        var state = view.__moonfinState;
        if (!state.downloadsTabTimer) {
            state.downloadsTabTimer = setInterval(function () { updateDownloadsTabVisibility(view); }, 10000);
        }
        ApiClient.getJSON(ApiClient.getUrl('Moonfin/Transcodes/Active')).then(function (jobs) {
            var navItem = view.querySelector('.moonfinNavItem[data-tab="syncs"]');
            // An open tab stays, so a download finishing doesn't move the admin elsewhere.
            setAdminTabVisible(view, 'syncs', !!(jobs && jobs.length) || navItem.classList.contains('is-active'));
        }, function () {
            clearInterval(state.downloadsTabTimer);
            state.downloadsTabTimer = null;
            setAdminTabVisible(view, 'syncs', true);
        });
    }

    var WATCH_PARTY_STATES = { waiting: 'Starting', paused: 'Paused', playing: 'Playing' };

    function loadWatchPartyRooms(view) {
        var list = view.querySelector('#WatchPartyRoomsList');
        var summary = view.querySelector('#WatchPartyRoomsSummary');
        if (!list) return;

        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        function call(method, path, body) {
            return fetch(serverUrl + '/Moonfin/Admin/WatchParty/' + path, {
                method: method,
                headers: moonfinAuthHeaders(),
                body: body ? JSON.stringify(body) : undefined
            }).then(parseJsonResponse);
        }

        function reload() { loadWatchPartyRooms(view); }

        if (list.dataset.bound !== 'true') {
            list.dataset.bound = 'true';
            view.querySelector('#WatchPartyRoomsRefresh').addEventListener('click', reload);
            list.addEventListener('click', function (e) {
                var close = e.target.closest('[data-wp-close]');
                var remove = e.target.closest('[data-wp-remove]');
                if (close && confirm('Close this room for everyone in it?')) {
                    call('POST', 'Rooms/' + encodeURIComponent(close.getAttribute('data-wp-close')) + '/Close').then(reload, reload);
                } else if (remove) {
                    call('POST', 'Rooms/' + encodeURIComponent(remove.getAttribute('data-wp-room')) + '/Remove', { member_id: remove.getAttribute('data-wp-remove') }).then(reload, reload);
                }
            });
        }

        call('GET', 'Rooms').then(function (data) {
            var rooms = (data && data.rooms) || [];
            summary.textContent = rooms.length === 0
                ? 'No rooms are open.'
                : (rooms.length === 1 ? '1 open' : rooms.length + ' open');
            list.innerHTML = rooms.map(function (room) {
                var status = room.phase === 'playing' ? (WATCH_PARTY_STATES[room.playback_state] || 'Playing') : 'In the lobby';
                var started = new Date(room.created_at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
                var people = room.members.length === 1 ? '1 person' : room.members.length + ' people';
                var members = room.members.map(function (member) {
                    var action = member.is_host
                        ? '<span class="fieldDescription">Host</span>'
                        : '<button is="emby-button" type="button" class="raised" data-wp-remove="' + esc(member.member_id) + '" data-wp-room="' + esc(room.room_id) + '"><span>Remove</span></button>';
                    return '<div style="display:flex;align-items:center;gap:0.8em;padding:0.3em 0;">'
                        + '<span style="flex:1;">' + esc(member.display_name) + (member.connected ? '' : ' <span class="fieldDescription">(away)</span>') + '</span>'
                        + action + '</div>';
                }).join('');
                return '<div style="border:1px solid rgba(255,255,255,0.1);border-radius:4px;padding:0.8em;margin-bottom:0.6em;">'
                    + '<div style="display:flex;flex-wrap:wrap;align-items:center;gap:0.8em;">'
                    + '<strong style="flex:1;min-width:12em;">' + esc(room.content_label || 'Nothing picked yet') + '</strong>'
                    + '<span>' + esc(room.host_name) + ' hosts · ' + people + ' · since ' + esc(started) + '</span>'
                    + '<span>' + status + (room.has_pin ? ' · PIN' : '') + '</span>'
                    + '<button is="emby-button" type="button" class="raised" data-wp-close="' + esc(room.room_id) + '"><span>Close room</span></button>'
                    + '</div>'
                    + '<details style="margin-top:0.5em;"><summary>People</summary>' + members + '</details>'
                    + '</div>';
            }).join('');
        }, function () {
            summary.textContent = "Couldn't load the rooms.";
        });
    }

    function loadAdminPins(view) {
        var list = view.querySelector('#AdminPinList');
        if (!list) return;

        var result = view.querySelector('#AdminPinResult');
        function say(text, isError) {
            result.style.display = text ? '' : 'none';
            result.textContent = text || '';
            result.style.color = isError ? '#d9534f' : '';
        }

        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        function send(method, id, body) {
            return fetch(serverUrl + '/Moonfin/Users/' + encodeURIComponent(id) + '/Pin', {
                method: method,
                headers: moonfinAuthHeaders(),
                body: body ? JSON.stringify(body) : undefined
            }).then(parseJsonResponse);
        }

        fetch(serverUrl + '/Moonfin/Admin/Pins', { method: 'GET', headers: moonfinAuthHeaders() })
            .then(parseJsonResponse)
            .then(function (users) {
                users = Array.isArray(users) ? users : [];
                list.innerHTML = '';
                users.forEach(function (user) {
                    var row = document.createElement('div');
                    row.style.margin = '0 0 1.2em';

                    var title = document.createElement('div');
                    title.style.fontWeight = '600';
                    row.appendChild(title);

                    var input = document.createElement('input');
                    input.type = 'password';
                    input.maxLength = 4;
                    input.setAttribute('inputmode', 'numeric');
                    input.setAttribute('autocomplete', 'off');
                    input.placeholder = '4 digits';
                    input.style.width = '6em';
                    input.style.marginRight = '0.6em';
                    row.appendChild(input);

                    var setBtn = document.createElement('button');
                    setBtn.type = 'button';
                    setBtn.setAttribute('is', 'emby-button');
                    setBtn.className = 'raised';
                    setBtn.style.marginRight = '0.6em';
                    row.appendChild(setBtn);

                    var removeBtn = document.createElement('button');
                    removeBtn.type = 'button';
                    removeBtn.setAttribute('is', 'emby-button');
                    removeBtn.className = 'raised';
                    removeBtn.textContent = 'Remove PIN';
                    row.appendChild(removeBtn);

                    function show(hasPin) {
                        title.textContent = user.name + (user.isAdministrator ? ' (administrator)' : '') + ': ' + (hasPin ? 'PIN set' : 'no PIN');
                        setBtn.textContent = hasPin ? 'Change PIN' : 'Set PIN';
                        removeBtn.style.display = hasPin ? '' : 'none';
                    }

                    function done(promise, message, hasPin) {
                        setBtn.disabled = true;
                        removeBtn.disabled = true;
                        return promise.then(function () {
                            input.value = '';
                            show(hasPin);
                            say(message, false);
                        }, function () {
                            say('Couldn\'t save the PIN for ' + user.name + '.', true);
                        }).then(function () {
                            setBtn.disabled = false;
                            removeBtn.disabled = false;
                        });
                    }

                    setBtn.addEventListener('click', function () {
                        if (!/^[0-9]{4}$/.test(input.value)) {
                            say('A PIN is exactly four digits.', true);
                            return;
                        }
                        done(send('PUT', user.id, { pin: input.value }), 'Saved the PIN for ' + user.name + '.', true);
                    });

                    removeBtn.addEventListener('click', function () {
                        done(send('DELETE', user.id), 'Removed the PIN for ' + user.name + '.', false);
                    });

                    show(user.hasPin);
                    list.appendChild(row);
                });
                say('', false);
                setAdminTabVisible(view, 'accounts', users.some(function (user) { return user.hasPin; }));
            })
            .catch(function () {
                setAdminTabVisible(view, 'accounts', true);
                say('Couldn\'t load the users.', true);
            });
    }

    // Saves the whole order, so the app shows the messages in the same sequence as this list.
    function moveMessage(view, from, to) {
        var items = view.__moonfinMessagesCache;
        items.splice(to, 0, items.splice(from, 1)[0]);

        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        fetch(serverUrl + '/Moonfin/Admin/Messages/Order', {
            method: 'POST',
            headers: moonfinAuthHeaders(),
            body: JSON.stringify({
                Ids: items.map(function (item) { return item.Id || item.id; })
            })
        })
            .then(parseJsonResponse)
            .catch(function (error) {
                setMessageResult(
                    view,
                    (error && error.message) ? error.message : 'Could not save the new order.',
                    '#d9534f'
                );
                loadMessagesList(view);
            });
    }

    function saveMessage(view) {
        var saveBtn = view.querySelector('#MessageSaveBtn');
        var title = (view.querySelector('#MessageTitle').value || '').trim();
        var body = (view.querySelector('#MessageBody').value || '').trim();

        if (!title && !body) {
            setMessageResult(view, 'Enter a title or a message.', '#d9534f');
            return;
        }

        var audience = view.querySelector('#MessageAudience').value;
        var targetSelect = view.querySelector('#MessageTargets');
        var targetUserIds = [];
        if (audience === 'users' && targetSelect) {
            targetUserIds = Array.prototype.filter.call(targetSelect.options, function (option) {
                return option.selected;
            }).map(function (option) { return option.value; });

            if (targetUserIds.length === 0) {
                setMessageResult(view, 'Pick at least one user, or change who sees it.', '#d9534f');
                return;
            }
        }

        var payload = {
            Id: view.__moonfinEditingMessageId || '',
            Title: title,
            Body: body,
            Color: view.querySelector('#MessageColor').value,
            Delivery: view.querySelector('#MessageDelivery').value,
            Audience: audience,
            TargetUserIds: targetUserIds,
            ActionLabel: (view.querySelector('#MessageActionLabel').value || '').trim(),
            ActionUrl: (view.querySelector('#MessageActionUrl').value || '').trim(),
            StartUtc: messageDateFromInput(view.querySelector('#MessageStart').value),
            EndUtc: messageDateFromInput(view.querySelector('#MessageEnd').value)
        };

        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';
        var wasEditing = !!view.__moonfinEditingMessageId;

        if (saveBtn) saveBtn.disabled = true;
        setMessageResult(view, '', '');

        fetch(serverUrl + '/Moonfin/Admin/Messages', {
            method: 'POST',
            headers: moonfinAuthHeaders(),
            body: JSON.stringify(payload)
        })
            .then(parseJsonResponse)
            .then(function (response) {
                var saved = response.item || response.Item || {};
                var warnings = [];

                if (payload.ActionUrl && !(saved.ActionUrl || saved.actionUrl)) {
                    warnings.push('the link was dropped, it must start with http:// or https://');
                }
                if (payload.EndUtc && !(saved.EndUtc || saved.endUtc)) {
                    warnings.push('the end date was dropped, it was before the start date');
                }

                var message = wasEditing ? 'Message updated.' : 'Message saved.';
                if (warnings.length) message += ' Note: ' + warnings.join(', ') + '.';

                // resetMessageForm clears the result line, so set it afterwards.
                resetMessageForm(view);
                setMessageResult(view, message, warnings.length ? '#f0ad4e' : '#52b54b');
                loadMessagesList(view);
            })
            .catch(function (error) {
                setMessageResult(view, (error && error.message) ? error.message : 'Save failed.', '#d9534f');
            })
            .finally(function () {
                if (saveBtn) saveBtn.disabled = false;
            });
    }

    function deleteMessage(view, messageId) {
        if (!messageId) return;
        if (!window.confirm('Delete this message?')) return;

        var serverUrl = ApiClient.serverAddress ? ApiClient.serverAddress() : '';

        fetch(serverUrl + '/Moonfin/Admin/Messages/' + encodeURIComponent(messageId), {
            method: 'DELETE',
            headers: moonfinAuthHeaders()
        })
            .then(parseJsonResponse)
            .then(function () {
                if (view.__moonfinEditingMessageId === messageId) resetMessageForm(view);
                setMessageResult(view, 'Message deleted.', '#52b54b');
                loadMessagesList(view);
            })
            .catch(function (error) {
                setMessageResult(view, (error && error.message) ? error.message : 'Delete failed.', '#d9534f');
            });
    }

    function initializeDefaultsSubtabs(view) {
        var subnav = view.querySelector('.defaultsSubnavBar');
        if (!subnav || subnav.dataset.bound) return;
        subnav.dataset.bound = 'true';

        subnav.addEventListener('click', function (e) {
            var btn = e.target.closest('.defaultsSubtabBtn');
            if (!btn) return;
            var subtab = btn.dataset.subtab;
            if (!subtab) return;

            var buttons = subnav.querySelectorAll('.defaultsSubtabBtn');
            buttons.forEach(function (b) { b.classList.remove('active'); });
            btn.classList.add('active');

            var panels = view.querySelectorAll('.defaultsSubtabPanel');
            panels.forEach(function (p) {
                if (p.dataset.subtab === subtab) {
                    p.classList.add('active');
                } else {
                    p.classList.remove('active');
                }
            });
        });
    }

    var DEFAULTS_PROFILE_NAMES = ['global', 'tv', 'desktop', 'mobile'];
    var DEFAULTS_PROFILE_LABELS = { global: 'Global', tv: 'TV', desktop: 'Desktop', mobile: 'Mobile' };

    // profiles holds each profile's defaults as the form last read them. baseline is what the form
    // reads back as before anyone touches it, and globalLabels what each select shows on Global.
    var defaultsState = { profiles: {}, active: 'global', generation: 0, baseline: null, globalLabels: {}, user: null, userRequest: 0 };

    // While one user's settings are being edited, defaultsState.profiles holds theirs and
    // defaultsState.user keeps the admin's own defaults.
    function adminDefaults() {
        return defaultsState.user ? defaultsState.user.defaults : defaultsState.profiles;
    }

    // The Actions tab's Apply Defaults and Copy Settings choices. users are the accounts, targets
    // what the user lists offer, and off marks the profiles unticked.
    var actionsState = {
        users: [],
        targets: [],
        apply: { users: 'all', pickedUsers: [], off: {}, settings: 'all', pickedRows: null, mode: 'merge' },
        copy: { from: '', source: null, loading: false, to: [], off: {}, settings: 'all', pickedRows: null, mode: 'merge' }
    };

    // Unlike esc, safe inside attribute values too.
    function escText(value) {
        return String(value == null ? '' : value).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
    }

    // Stands for the defaults in Copy Settings' list of who to copy to.
    var DEFAULTS_TARGET = { Id: 'defaults', Name: 'Defaults for everyone' };

    function isSetDefault(value) {
        if (value == null || value === '') return false;
        if (Array.isArray(value)) return value.length > 0;
        if (typeof value === 'object') {
            return Object.keys(value).some(function(key) { return isSetDefault(value[key]); });
        }
        return true;
    }

    // Server JSON can come back with its keys in another order, so objects compare by sorted keys.
    function canonicalJson(value) {
        if (Array.isArray(value)) return '[' + value.map(canonicalJson).join(',') + ']';
        if (value && typeof value === 'object') {
            return '{' + Object.keys(value).sort().map(function(key) {
                return JSON.stringify(key) + ':' + canonicalJson(value[key]);
            }).join(',') + '}';
        }
        return JSON.stringify(value == null ? null : value);
    }

    // Hosts where an account has several profiles, like Silo, offer the account and each profile.
    function actionTargets(users) {
        var targets = [];
        users.forEach(function(user) {
            var profiles = user.Profiles || [];
            if (profiles.length < 2) {
                targets.push({ Id: user.Id, Name: user.Name });
                return;
            }
            targets.push({ Id: user.Id, Name: user.Name + ' (all profiles)', allProfiles: true });
            profiles.forEach(function(profile) {
                targets.push({ Id: profile.Id, Name: profile.Primary ? user.Name : user.Name + ' > ' + profile.Name });
            });
        });
        return targets;
    }

    // The fields a profile has something set in. Some fields cover more than one key.
    function setFieldIds(profile) {
        var ids = {};
        Object.keys(profile || {}).forEach(function(key) {
            if (isSetDefault(profile[key])) ids[settingFieldId(key)] = true;
        });
        return Object.keys(ids);
    }

    function countSetDefaults(profile) {
        return setFieldIds(profile).length;
    }

    function plural(count, noun) {
        return count + ' ' + noun + (count === 1 ? '' : 's');
    }

    function joinWithAnd(items) {
        if (items.length < 2) return items.join('');
        return items.slice(0, -1).join(', ') + ' and ' + items[items.length - 1];
    }

    function inheritOptions(view) {
        return Array.prototype.slice.call(view.querySelectorAll('.moonfinTabPanel[data-tab="defaults"] select'))
            .map(function(select) {
                var option = select.querySelector('option[value=""], option[value="unset"]');
                if (!option) return null;
                if (!option.dataset.globalText) option.dataset.globalText = option.textContent;
                return /^Not set/.test(option.dataset.globalText) ? { select: select, option: option } : null;
            })
            .filter(Boolean);
    }

    function snapshotGlobalLabels(view) {
        defaultsState.globalLabels = {};
        inheritOptions(view).forEach(function(entry) {
            var picked = entry.select.options[entry.select.selectedIndex];
            if (entry.select.id && picked && picked !== entry.option) {
                defaultsState.globalLabels[entry.select.id] = picked.textContent;
            }
        });
    }

    // On a device profile the unset choice reads as what that device falls back to.
    function relabelInheritOptions(view) {
        var device = defaultsState.active !== 'global';
        inheritOptions(view).forEach(function(entry) {
            var fallback = defaultsState.globalLabels[entry.select.id];
            entry.option.textContent = device
                ? (defaultsState.user ? 'Not set here (' : 'Same as Global (') + (fallback || 'user decides') + ')'
                : entry.option.dataset.globalText;
        });
    }

    // Save writes to the picked user only from the User defaults tab, so only there does it say so.
    function refreshSaveLabel(view) {
        var user = defaultsState && defaultsState.user;
        var panel = view.querySelector('.moonfinTabPanel[data-tab="defaults"]');
        var label = view.querySelector('.moonfinSaveBar .button-submit span');
        if (label) label.textContent = user && panel && panel.classList.contains('is-active') ? 'Save to ' + user.name : 'Save';
    }

    function refreshProfileSwitcher(view) {
        Array.prototype.forEach.call(view.querySelectorAll('.moonfinProfileBtn'), function(button) {
            var name = button.dataset.profile;
            var active = name === defaultsState.active;
            var count = countSetDefaults(defaultsState.profiles[name]);
            button.classList.toggle('is-active', active);
            button.setAttribute('aria-pressed', active ? 'true' : 'false');
            button.querySelector('.moonfinProfileCount').textContent = count ? count + ' set' : 'None set';
        });
        var label = DEFAULTS_PROFILE_LABELS[defaultsState.active];
        var user = defaultsState.user;
        // The view is the page itself.
        view.classList.toggle('is-editing-user', !!user);
        view.querySelector('.moonfinProfileBtn[data-profile="global"] .moonfinProfileLabel').textContent = user ? 'All devices' : 'Global';
        view.querySelector('.moonfinScopeTitle').textContent = user ? user.name + '\'s settings' : 'Defaults for everyone';
        refreshSaveLabel(view);
        view.querySelector('.moonfinScopeAvatar').innerHTML = user
            ? escText(user.name.replace(/\s*\(.*$/, '').split(/[\s>]+/).filter(Boolean).slice(0, 2).map(function(word) { return word.charAt(0).toUpperCase(); }).join(''))
            : '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 12.75c1.63 0 3.07.39 4.24.9 1.08.48 1.76 1.56 1.76 2.73V18H6v-1.61c0-1.18.68-2.26 1.76-2.73 1.17-.52 2.61-.91 4.24-.91zM4 13c1.1 0 2-.9 2-2s-.9-2-2-2-2 .9-2 2 .9 2 2 2zm1.13 1.1c-.37-.06-.74-.1-1.13-.1-.99 0-1.93.21-2.78.58C.48 14.9 0 15.62 0 16.43V18h4.5v-1.61c0-.83.23-1.61.63-2.29zM20 13c1.1 0 2-.9 2-2s-.9-2-2-2-2 .9-2 2 .9 2 2 2zm4 3.43c0-.81-.48-1.53-1.22-1.85-.85-.37-1.79-.58-2.78-.58-.39 0-.76.04-1.13.1.4.68.63 1.46.63 2.29V18H24v-1.57zM12 6c1.66 0 3 1.34 3 3s-1.34 3-3 3-3-1.34-3-3 1.34-3 3-3z"/></svg>';
        view.querySelector('[data-scope-back]').hidden = !user;
        renderTailoredBadges(view);
        view.querySelector('#DefaultsProfileHint').textContent = user ? (defaultsState.active === 'global'
            ? 'A change here reaches every device ' + user.name + ' uses. A setting that differs between their devices shows as Not set.'
            : 'A change here reaches only ' + user.name + '\'s ' + label + ' devices.') +
            ' A value that differs from everyone\'s default becomes Tailored: Apply Defaults leaves it alone, and ' + user.name + ' can still change it.'
            : defaultsState.active === 'global'
            ? 'Global defaults cover every device. Not set means the user decides.'
            : label + ' defaults sit on top of the Global defaults on ' + label + ' devices. Leave a setting on Same as Global to use the Global default there.';
    }

    // Settings that share a form field, or whose field isn't named Default plus the key.
    var SETTING_FIELD_IDS = {
        customThemeId: 'DefaultVisualTheme',
        homeBackdropEnabled: 'DefaultHomeBackdropStyle',
        episodePreviewEnabled: 'DefaultMediaPreviewMode',
        homeSections: 'DefaultHomeRowOrder',
        mediaBarExcludedGenres: 'DefaultGenrePicker',
        mediaBarLibraryIds: 'DefaultLibraryPicker',
        mediaBarCollectionIds: 'DefaultCollectionPicker',
        screensaverLibraryIds: 'DefaultScreensaverLibraryPicker',
        calendarLibraryIds: 'DefaultCalendarLibraryPicker',
        screensaverCollectionIds: 'DefaultScreensaverCollectionPicker',
        screensaverExcludedGenres: 'DefaultScreensaverGenrePicker',
        mdblistRatingSources: 'DefaultMdblistRatingSourcesList',
        homeRowsMdblistRatingSources: 'DefaultHomeRowsMdblistRatingSourcesList',
        mediaBarMdblistRatingSources: 'DefaultMediaBarMdblistRatingSourcesList',
        seerrRows: 'DefaultSeerrDiscoveryList',
        mediaSegmentActions: 'DefaultSegmentActionIntro',
        bottomNavbarTabs: 'DefaultBottomNavbarTab1',
        seasonalRowHiddenHolidays: 'DefaultSeasonalRowHolidays'
    };
    var SETTING_FIELD_PATTERNS = [
        [/^(detailMetadataOrder|hiddenDetailMetadata)(Tv|Mobile|Desktop)$/, 'DefaultDetailMetadataList'],
        [/^(detailButtonOrder|hiddenDetailButtons)(Tv|Mobile|Desktop)$/, 'DefaultDetailButtonsList'],
        [/^hiddenDetailSections(Tv|Mobile|Desktop)$/, 'DefaultDetailSectionsList'],
        [/^(osdButtonOrder|hiddenOsdButtons)(Tv|Mobile|Desktop)$/, 'DefaultOsdButtonsList']
    ];
    var SETTING_LABELS = {
        DefaultHomeRowOrder: 'Home rows and order',
        DefaultSegmentActionIntro: 'Segment actions',
        DefaultHomeRowImageTypes: 'Per-Row Image Types'
    };

    function settingFieldId(key) {
        if (SETTING_FIELD_IDS[key]) return SETTING_FIELD_IDS[key];
        for (var i = 0; i < SETTING_FIELD_PATTERNS.length; i++) {
            if (SETTING_FIELD_PATTERNS[i][0].test(key)) return SETTING_FIELD_PATTERNS[i][1];
        }
        return 'Default' + key.charAt(0).toUpperCase() + key.slice(1);
    }

    function settingFieldLabel(view, el, key) {
        if (el && SETTING_LABELS[el.id]) return SETTING_LABELS[el.id];
        var label = el && view.querySelector('label[for="' + el.id + '"]');
        var box = el && !label ? el.closest('.inputContainer, .selectContainer') : null;
        label = label || (box && box.querySelector('.inputLabel, .selectLabel'));
        var text = label ? label.textContent.trim() : '';
        return text || key.replace(/([A-Z])/g, ' $1').replace(/^./, function(c) { return c.toUpperCase(); })
            .replace(/\b(Ass|Pgs|Hdr|Oled|Ime|Mb|Tv|Osd)\b/g, function(word) { return word.toUpperCase(); });
    }

    function settingValueText(el, value) {
        if (Array.isArray(value)) return plural(value.length, 'item');
        if (typeof value === 'object') return 'Set';
        if (el && el.tagName === 'SELECT') {
            var match = Array.prototype.find.call(el.options, function(option) { return option.value === String(value); });
            if (match) return match.textContent;
        }
        var text = String(value);
        return text.length > 32 ? text.slice(0, 31) + '...' : text;
    }

    // One row per form field across the given profiles, each listing the keys it covers and
    // the value it holds in each profile, in the order the User defaults tab shows them.
    function buildSettingRows(view, entries) {
        var rows = {};
        var personal = { seerrApiKey: true, mdblistApiKey: true, tmdbApiKey: true, hiddenContinueWatchingItems: true, hiddenNextUpSeries: true };
        entries.forEach(function(entry) {
            Object.keys(entry.profile || {}).forEach(function(key) {
                if (personal[key] || !isSetDefault(entry.profile[key])) return;
                var id = settingFieldId(key);
                var el = view.querySelector('#' + id);
                var rowId = el ? id : 'key:' + key;
                var row = rows[rowId];
                if (!row) {
                    var panel = el && el.closest('.defaultsSubtabPanel');
                    var tab = panel && view.querySelector('.defaultsSubtabBtn[data-subtab="' + panel.dataset.subtab + '"]');
                    row = rows[rowId] = {
                        id: rowId,
                        el: el,
                        label: settingFieldLabel(view, el, key),
                        group: tab ? tab.textContent.trim() : 'Other',
                        keys: [],
                        values: []
                    };
                }
                if (row.keys.indexOf(key) === -1) row.keys.push(key);
                var value = id === 'DefaultVisualTheme' ? themeSelectValue(entry.profile) : entry.profile[key];
                var valueText = entry.label + ': ' + settingValueText(el, value);
                if (row.values.every(function(v) { return v.indexOf(entry.label + ':') !== 0; })) {
                    row.values.push(valueText);
                }
            });
        });
        return Object.keys(rows).map(function(id) { return rows[id]; }).sort(function(a, b) {
            if (a.el && b.el) return a.el.compareDocumentPosition(b.el) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1;
            return a.el ? -1 : b.el ? 1 : a.label.localeCompare(b.label);
        });
    }

    // Opens the settings popup. Resolves with the picked row ids, or null when it's closed.
    function openSettingsPicker(view, options) {
        var dialog = view.querySelector('#MoonfinSettingsPicker');
        var list = dialog.querySelector('.moonfinPickerList');
        var search = dialog.querySelector('.moonfinPickerSearch');
        var onlyPicked = dialog.querySelector('.moonfinPickerOnly');
        var useButton = dialog.querySelector('[data-picker="use"]');
        var picked = {};
        (options.picked || options.rows.map(function(row) { return row.id; })).forEach(function(id) { picked[id] = true; });
        var opener = document.activeElement;

        // Emby has light and dark themes, so the popup borrows the page's own background.
        var surface = view;
        while (surface && /rgba\(0, 0, 0, 0\)|transparent/.test(getComputedStyle(surface).backgroundColor)) surface = surface.parentElement;
        dialog.querySelector('.moonfinPicker').style.background = surface ? getComputedStyle(surface).backgroundColor : '';
        dialog.querySelector('#MoonfinPickerTitle').textContent = options.title;
        dialog.querySelector('.moonfinPickerSub').textContent = options.subtitle || '';
        dialog.querySelector('.moonfinPickerNote').textContent = options.note || '';
        search.value = '';
        onlyPicked.checked = false;

        function pickedIds() {
            return options.rows.filter(function(row) { return picked[row.id]; }).map(function(row) { return row.id; });
        }

        // Toggling a box only refreshes the counts, so keyboard focus stays on it.
        function refresh() {
            Array.prototype.forEach.call(list.querySelectorAll('.moonfinPickerGroup'), function(group) {
                var boxes = group.querySelectorAll('input[data-row]');
                var count = 0;
                Array.prototype.forEach.call(boxes, function(box) {
                    box.checked = !!picked[box.dataset.row];
                    box.closest('.moonfinPickerRow').classList.toggle('is-picked', box.checked);
                    if (box.checked) count++;
                });
                group.querySelector('.moonfinPickerGroupCount').textContent = count + ' of ' + boxes.length + ' picked';
                group.querySelector('.moonfinPickerBulk').textContent = count === boxes.length ? 'None' : 'All';
            });
            var total = pickedIds().length;
            dialog.querySelector('.moonfinPickerCount').textContent = total + ' of ' + options.rows.length + ' picked';
            useButton.disabled = total === 0;
            useButton.textContent = total === 0 ? 'Pick at least one' : 'Use ' + plural(total, 'setting');
        }

        function render() {
            var query = search.value.trim().toLowerCase();
            var groups = {};
            var order = [];
            options.rows.forEach(function(row) {
                if (query && row.label.toLowerCase().indexOf(query) === -1) return;
                if (onlyPicked.checked && !picked[row.id]) return;
                if (!groups[row.group]) { groups[row.group] = []; order.push(row.group); }
                groups[row.group].push(row);
            });
            var html = '';
            order.forEach(function(group) {
                html += '<details class="moonfinPickerGroup" open><summary><span class="moonfinPickerGroupName">' + escText(group) + '</span>' +
                    '<span class="moonfinPickerGroupCount"></span></summary>' +
                    '<button type="button" class="moonfinPickerBulk" data-group="' + escText(group) + '"></button>';
                groups[group].forEach(function(row) {
                    html += '<label class="moonfinPickerRow">' +
                        '<input type="checkbox" data-row="' + escText(row.id) + '">' +
                        '<span class="moonfinPickerLabel">' + escText(row.label) + '</span>' +
                        '<span class="moonfinPickerValue">' + escText(row.values.join(', ')) + '</span></label>';
                });
                html += '</details>';
            });
            list.innerHTML = html || '<p class="moonfinPickerEmpty">No settings match.</p>';
            refresh();
        }

        return new Promise(function(resolve) {
            function close(result) {
                dialog.hidden = true;
                dialog.removeEventListener('click', onClick);
                dialog.removeEventListener('change', onChange);
                dialog.removeEventListener('keydown', onKey);
                search.removeEventListener('input', render);
                if (opener && opener.focus) opener.focus();
                resolve(result);
            }
            function onClick(e) {
                var action = e.target.closest('[data-picker]');
                var bulk = e.target.closest('.moonfinPickerBulk');
                if (e.target === dialog || (action && action.dataset.picker === 'cancel')) return close(null);
                if (action && action.dataset.picker === 'use') return close(pickedIds());
                if (action && (action.dataset.picker === 'all' || action.dataset.picker === 'none')) {
                    options.rows.forEach(function(row) { picked[row.id] = action.dataset.picker === 'all'; });
                    return refresh();
                }
                if (bulk) {
                    var groupRows = options.rows.filter(function(row) { return row.group === bulk.dataset.group; });
                    var all = groupRows.every(function(row) { return picked[row.id]; });
                    groupRows.forEach(function(row) { picked[row.id] = !all; });
                    refresh();
                }
            }
            function onChange(e) {
                if (e.target.dataset.row) {
                    picked[e.target.dataset.row] = e.target.checked;
                    refresh();
                } else if (e.target === onlyPicked) {
                    render();
                }
            }
            function onKey(e) {
                if (e.key === 'Escape') close(null);
            }
            dialog.addEventListener('click', onClick);
            dialog.addEventListener('change', onChange);
            dialog.addEventListener('keydown', onKey);
            search.addEventListener('input', render);
            render();
            dialog.hidden = false;
            search.focus();
        });
    }

    function afterDefaultsPopulated(view, defaults) {
        if (defaultsState.active === 'global') snapshotGlobalLabels(view);
        // What the form was filled from, and how it reads before anyone touches it.
        defaultsState.populated = Object.assign({}, defaults);
        defaultsState.baseline = Object.assign({}, defaults);
        collectDefaults(view, defaultsState.baseline);
        relabelInheritOptions(view);
        refreshProfileSwitcher(view);
        applyOnlySet(view);
    }

    // Reads the form into the profile being edited. Some pickers start out showing a layout nobody
    // set, so a field still reading as it did when it was filled keeps what was saved. A device
    // keeps only what differs from Global, but a user's settings aren't layered like that.
    function collectActiveDefaults(view) {
        var baseline = defaultsState.baseline;
        if (!baseline) return;
        var collected = Object.assign({}, defaultsState.profiles[defaultsState.active]);
        collectDefaults(view, collected);
        var global = defaultsState.active === 'global' || defaultsState.user ? null : defaultsState.profiles.global;
        Object.keys(collected).forEach(function(key) {
            if (canonicalJson(collected[key]) === canonicalJson(baseline[key])) collected[key] = defaultsState.populated[key];
            if (global && canonicalJson(collected[key]) === canonicalJson(global[key])) collected[key] = null;
        });
        defaultsState.profiles[defaultsState.active] = collected;
    }

    // The server takes the home layout whole, so its keys are always saved together.
    var USER_LAYOUT_KEYS = ['homeSections', 'homeRowOrder'];

    function showDefaultsUserNote(view, text, ok) {
        var note = view.querySelector('#DefaultsUserNote');
        note.textContent = text || (defaultsState.user
            ? 'Save changes only their settings. They can still change them in the app.'
            : 'Pick a user to change their own settings instead.');
        note.classList.toggle('is-error', !ok);
    }

    // What Apply Defaults leaves alone on a profile, by the server's rule: its own tailored
    // settings, those tailored for all devices where the device has no different value of
    // its own, and the whole home layout.
    function tailoredKeys(name) {
        var settings = defaultsState.user ? defaultsState.user.settings : {};
        var all = settings.tailoredSettings || {};
        var layer = settings[name] || {};
        function own(key) {
            return layer[key] != null && canonicalJson(layer[key]) !== canonicalJson((settings.global || {})[key]);
        }
        var ownLayout = USER_LAYOUT_KEYS.some(own);
        var keys = (all[name] || []).concat(name === 'global' ? [] : (all.global || []).filter(function(key) {
            return !own(key) && !(ownLayout && USER_LAYOUT_KEYS.indexOf(key) !== -1);
        }));
        if (keys.some(function(key) { return USER_LAYOUT_KEYS.indexOf(key) !== -1; })) keys = keys.concat(USER_LAYOUT_KEYS);
        return keys.filter(function(key, index) { return keys.indexOf(key) === index; });
    }

    function renderTailoredBadges(view) {
        Array.prototype.forEach.call(view.querySelectorAll('.moonfinTailoredBadge'), function(badge) {
            badge.parentNode.classList.remove('is-tailored');
            badge.remove();
        });
        tailoredKeys(defaultsState.active).forEach(function(key) {
            var el = view.querySelector('#' + settingFieldId(key));
            var box = el && (el.closest('.inputContainer, .checkboxContainer, .selectContainer') || el.parentNode);
            if (!box || box.querySelector('.moonfinTailoredBadge')) return;
            var badge = document.createElement('span');
            badge.className = 'moonfinTailoredBadge';
            badge.title = 'Only ' + defaultsState.user.name + ' has this. Apply Defaults leaves it alone.';
            badge.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M19 9l1.25-2.75L23 5l-2.75-1.25L19 1l-1.25 2.75L15 5l2.75 1.25L19 9zm-7.5.5L9 4 6.5 9.5 1 12l5.5 2.5L9 20l2.5-5.5L17 12l-5.5-2.5zM19 15l-1.25 2.75L15 19l2.75 1.25L19 23l1.25-2.75L23 19l-2.75-1.25L19 15z"/></svg>Tailored';
            box.classList.add('is-tailored');
            box.insertBefore(badge, box.firstChild);
        });
    }

    // A user's settings as the form edits them. All devices shows what Global and every
    // device they have agree on, since the apps save everything to their own device.
    function userFormProfiles(settings) {
        var out = {};
        var layers = [];
        DEFAULTS_PROFILE_NAMES.forEach(function(name) {
            out[name] = Object.assign({}, settings[name]);
            if (name !== 'global' && settings[name]) layers.push(Object.assign({}, settings.global, settings[name]));
        });
        if (layers.length) {
            var agreed = {};
            Object.keys(layers[0]).forEach(function(key) {
                var value = canonicalJson(layers[0][key]);
                if (layers.every(function(layer) { return canonicalJson(layer[key]) === value; })) agreed[key] = layers[0][key];
            });
            out.global = agreed;
        }
        return out;
    }

    function beginUserEdit(view, id, settings) {
        var defaults = adminDefaults();
        var profiles = userFormProfiles(settings);
        defaultsState.user = { id: id, name: userName(id), defaults: defaults, original: profiles, settings: settings };
        defaultsState.profiles = Object.assign({}, profiles);
        defaultsState.active = 'global';
        populateDefaults(view, defaultsState.profiles.global);
    }

    // What the admin changed, per profile and with Global first, so a device's own change wins.
    function userEdits(view) {
        var user = defaultsState.user;
        if (!user) return [];
        collectActiveDefaults(view);
        return DEFAULTS_PROFILE_NAMES.map(function(name) {
            var now = defaultsState.profiles[name], was = user.original[name];
            var edit = { profile: name, set: {}, unset: [] };
            function changed(key) {
                var before = isSetDefault(was[key]) ? canonicalJson(was[key]) : '';
                return before !== (isSetDefault(now[key]) ? canonicalJson(now[key]) : '');
            }
            var layout = USER_LAYOUT_KEYS.some(changed);
            Object.keys(Object.assign({}, was, now)).forEach(function(key) {
                if (!changed(key) && !(layout && USER_LAYOUT_KEYS.indexOf(key) !== -1)) return;
                if (isSetDefault(now[key])) edit.set[key] = now[key];
                else edit.unset.push(key);
            });
            return edit;
        }).filter(function(edit) { return edit.unset.length || Object.keys(edit.set).length; });
    }

    function editDefaultsFor(view, id, question) {
        var select = view.querySelector('#DefaultsUser');
        if (userEdits(view).length && !window.confirm(question || 'Discard your unsaved changes for ' + defaultsState.user.name + '?')) {
            select.value = defaultsState.user.id;
            return;
        }
        var request = ++defaultsState.userRequest;
        if (defaultsState.user) {
            defaultsState.profiles = defaultsState.user.defaults;
            defaultsState.user = null;
            defaultsState.active = 'global';
            populateDefaults(view, defaultsState.profiles.global);
        } else {
            collectActiveDefaults(view);
        }
        showDefaultsUserNote(view, '', true);
        if (!id) return;
        loading.show();
        fetch(ApiClient.serverAddress() + '/Moonfin/Settings/' + encodeURIComponent(id), { headers: moonfinAuthHeaders() })
            .then(function(response) { return response.status === 404 ? null : parseJsonResponse(response); })
            .then(function(settings) {
                if (request !== defaultsState.userRequest) return;
                if (!settings) throw new Error(userName(id) + ' has no saved Moonfin settings yet. They need to sign in to Moonfin once first.');
                // Keeps an edit to the defaults made while this loaded.
                collectActiveDefaults(view);
                beginUserEdit(view, id, settings);
                showDefaultsUserNote(view, '', true);
            })
            .catch(function(error) {
                if (request !== defaultsState.userRequest) return;
                select.value = '';
                refreshProfileSwitcher(view);
                showDefaultsUserNote(view, error && error.message ? error.message : 'Couldn\'t load that user\'s settings.', false);
            })
            .finally(function() { loading.hide(); });
    }

    // Apply Defaults and Copy Settings change what the picked user has, so the editor loads it again.
    function reloadEditedUser(view, ids) {
        var user = defaultsState.user;
        if (!user || (ids && ids.indexOf(user.id) === -1)) return;
        editDefaultsFor(view, user.id, user.name + '\'s settings changed. Load them again and drop your unsaved changes?');
    }

    function saveUserSettings(view, edits) {
        var user = defaultsState.user;
        var active = defaultsState.active;
        if (!edits.length) return showDefaultsUserNote(view, 'Nothing changed for ' + user.name + '.', true);
        var count = edits.reduce(function(sum, edit) { return sum + edit.unset.length + Object.keys(edit.set).length; }, 0);
        var settings = null;
        var saved = [];
        loading.show();
        edits.reduce(function(chain, edit) {
            return chain.then(function() {
                return fetch(ApiClient.serverAddress() + '/Moonfin/Admin/UserSettings', {
                    method: 'POST',
                    headers: moonfinAuthHeaders(),
                    body: JSON.stringify({ userId: user.id, profile: edit.profile, set: edit.set, unset: edit.unset })
                }).then(parseJsonResponse).then(function(payload) {
                    settings = payload.settings;
                    saved.push(edit.profile === 'global' ? 'All devices' : DEFAULTS_PROFILE_LABELS[edit.profile]);
                });
            });
        }, Promise.resolve())
            .then(function() {
                if (defaultsState.user !== user) return;
                beginUserEdit(view, user.id, settings);
                switchDefaultsProfile(view, active);
                var tailored = DEFAULTS_PROFILE_NAMES.reduce(function(sum, name) { return sum + tailoredKeys(name).length; }, 0);
                showDefaultsUserNote(view, 'Saved ' + plural(count, 'change') + ' for ' + user.name + '.' +
                    (tailored ? ' ' + user.name + ' has ' + plural(tailored, 'tailored setting') + ' that Apply Defaults leaves alone.' : ''), true);
            })
            .catch(function(error) {
                if (defaultsState.user !== user) return;
                // Saving again resends what already saved, which changes nothing.
                showDefaultsUserNote(view, (saved.length ? 'Saved the ' + joinWithAnd(saved) + ' changes but not the rest. ' : '') +
                    (error && error.message ? error.message : 'Request failed. Check the server log.'), false);
            })
            .finally(function() {
                loading.hide();
                refreshUnsaved(view);
            });
    }

    function switchDefaultsProfile(view, name) {
        if (!defaultsState.profiles[name] || name === defaultsState.active) return;
        collectActiveDefaults(view);
        if (defaultsState.active === 'global') snapshotGlobalLabels(view);
        defaultsState.active = name;
        populateDefaults(view, defaultsState.profiles[name]);
    }

    function userName(id) {
        if (id === DEFAULTS_TARGET.Id) return 'the defaults for everyone';
        var target = actionsState.targets.filter(function(t) { return t.Id === id; })[0];
        return target ? target.Name : 'Unknown user';
    }

    function setSegment(view, name, value) {
        Array.prototype.forEach.call(view.querySelectorAll('[data-seg="' + name + '"]'), function(button) {
            var on = button.dataset.value === value;
            button.classList.toggle('is-active', on);
            button.setAttribute('aria-pressed', on ? 'true' : 'false');
        });
    }

    function profileChipsHtml(kind, entries) {
        return entries.map(function(entry) {
            return '<button type="button" class="moonfinProfileChip' + (entry.on ? ' is-on' : '') + '" data-chip="' + kind + '" data-profile="' + entry.name + '"' +
                ' aria-pressed="' + (entry.on ? 'true' : 'false') + '"' + (entry.count === 0 ? ' disabled' : '') + '>' +
                '<span class="moonfinProfileChipBox" aria-hidden="true"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 16.2L4.8 12l-1.4 1.4L9 19 21 7l-1.4-1.4L9 16.2z"/></svg></span>' +
                '<span class="moonfinProfileChipText"><span class="moonfinProfileChipLabel">' + entry.label + '</span>' +
                '<span class="moonfinProfileChipSub">' + escText(entry.sub) + '</span></span></button>';
        }).join('');
    }

    function userChipsHtml(kind, ids, exclude) {
        var targets = (kind === 'copy' ? [DEFAULTS_TARGET] : []).concat(actionsState.targets);
        var html = ids.map(function(id) {
            var name = escText(id === DEFAULTS_TARGET.Id ? DEFAULTS_TARGET.Name : userName(id));
            return '<span class="moonfinUserChip">' + name +
                '<button type="button" data-remove="' + kind + '" data-user="' + escText(id) + '" aria-label="Remove ' + name + '">' +
                '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M19 6.4L17.6 5 12 10.6 6.4 5 5 6.4 10.6 12 5 17.6 6.4 19 12 13.4 17.6 19 19 17.6 13.4 12z"/></svg></button></span>';
        }).join('');
        var options = targets.filter(function(target) {
            return ids.indexOf(target.Id) === -1 && target.Id !== exclude;
        }).map(function(target) {
            return '<option value="' + escText(target.Id) + '">' + escText(target.Name) + '</option>';
        }).join('');
        if (options) {
            var add = kind === 'copy' ? 'Add a user or the defaults' : 'Add a user';
            html += '<select class="moonfinAddUser" data-add="' + kind + '" aria-label="' + add + '"><option value="">' + add + '</option>' + options + '</select>';
        }
        return html;
    }

    function pickedSummary(rows, pickedIds, noun) {
        var picked = rows.filter(function(row) { return pickedIds.indexOf(row.id) !== -1; });
        var names = picked.slice(0, 3).map(function(row) { return row.label; });
        var more = picked.length - names.length;
        return {
            count: picked.length,
            headline: picked.length + ' of ' + rows.length + ' ' + noun + ' picked',
            preview: names.join(', ') + (more > 0 ? ' and ' + more + ' more' : '')
        };
    }

    function profileEntries(kind) {
        var state = actionsState[kind];
        var profiles = kind === 'apply' ? adminDefaults() : state.source || {};
        var fromName = state.from ? userName(state.from) : '';
        return DEFAULTS_PROFILE_NAMES.map(function(name) {
            var count = countSetDefaults(profiles[name]);
            return {
                name: name,
                label: DEFAULTS_PROFILE_LABELS[name],
                count: count,
                on: count > 0 && !state.off[name],
                sub: count ? count + ' set' : kind === 'apply' ? 'No defaults set' : fromName ? fromName + ' has none' : 'Pick a user',
                profile: profiles[name]
            };
        });
    }

    function tickedEntries(kind) {
        return profileEntries(kind).filter(function(entry) { return entry.on; });
    }

    function renderActionsCard(view, kind) {
        var state = actionsState[kind];
        var isApply = kind === 'apply';
        var entries = profileEntries(kind);
        var on = entries.filter(function(entry) { return entry.on; });
        var rows = buildSettingRows(view, on);
        var pick = state.settings === 'pick';
        var destructive = state.mode === 'reset' && !pick;
        var root = view.querySelector(isApply ? '#ApplyDefaultsSection' : '#CopySettingsSection');
        if (!root) return;

        if (isApply) {
            setSegment(view, 'applyUsers', state.users);
            var usersBox = root.querySelector('#ApplyUserChips');
            usersBox.hidden = state.users !== 'pick';
            usersBox.innerHTML = userChipsHtml('apply', state.pickedUsers, null);
            root.querySelector('[data-seg="applyUsers"][data-value="all"]').textContent = 'All ' + actionsState.users.length + ' users';
        } else {
            root.querySelector('#CopyToChips').innerHTML = userChipsHtml('copy', state.to, state.from);
            var fromText = root.querySelector('#CopyFromProfiles');
            var saved = entries.filter(function(entry) { return entry.count > 0; }).map(function(entry) { return entry.label; });
            fromText.textContent = !state.from ? '' : state.loading ? 'Loading their settings...'
                : saved.length ? 'Has saved ' + joinWithAnd(saved) + (saved.length > 1 ? ' profiles' : ' profile')
                : 'Nothing saved yet, so there\'s nothing to copy.';
        }

        root.querySelector('.moonfinProfileChips').innerHTML = profileChipsHtml(kind, entries);

        var allLabel = isApply ? 'Every set default (' + rows.length + ')' : 'Everything ' + (state.from ? userName(state.from) : 'they') + ' saved';
        root.querySelector('[data-seg="' + kind + 'Settings"][data-value="all"]').textContent = allLabel;
        setSegment(view, kind + 'Settings', state.settings);
        var box = root.querySelector('.moonfinPickedBox');
        box.hidden = !pick;
        var summary = pickedSummary(rows, state.pickedRows || [], isApply ? 'defaults' : 'settings');
        if (pick) {
            box.querySelector('.moonfinPickedHeadline').textContent = summary.headline;
            box.querySelector('.moonfinPickedPreview').textContent = summary.preview;
        }
        var allNote = root.querySelector('.moonfinAllNote');
        if (allNote) allNote.hidden = pick;

        var mergeInput = root.querySelector('input[value="merge"]');
        var resetInput = root.querySelector('input[value="reset"]');
        mergeInput.checked = !destructive;
        resetInput.checked = destructive;
        resetInput.disabled = pick;
        resetInput.closest('.moonfinModeCard').classList.toggle('is-disabled', pick);
        root.querySelector('.moonfinModeOnlyAll').hidden = !pick;

        var names = joinWithAnd(on.map(function(entry) { return entry.label; }));
        var profileWord = on.length > 1 ? ' profiles' : ' profile';
        var text;
        var ok = true;
        if (isApply) {
            var who = state.users === 'all' ? 'all ' + actionsState.users.length + ' users' : joinWithAnd(state.pickedUsers.map(userName));
            if (!on.length) { text = 'Pick at least one profile.'; ok = false; }
            else if (state.users === 'pick' && !state.pickedUsers.length) { text = 'Add at least one user.'; ok = false; }
            else if (pick && !summary.count) { text = 'Choose at least one setting.'; ok = false; }
            else if (destructive) text = 'Erases the Moonfin settings of ' + who + ' and starts them over from the ' + names + ' defaults, tailored settings included.';
            else text = 'Writes ' + plural(pick ? summary.count : rows.length, pick ? 'picked default' : 'default') + ' into the ' + names + profileWord + ' of ' + who + '.';
        } else {
            var from = state.from ? userName(state.from) : '';
            var to = joinWithAnd(state.to.map(userName));
            if (!from) { text = 'Pick a user to copy from.'; ok = false; }
            else if (state.loading) { text = 'Loading their settings...'; ok = false; }
            else if (!on.length) { text = 'Pick at least one profile.'; ok = false; }
            else if (!state.to.length) { text = 'Add at least one user, or the defaults, to copy to.'; ok = false; }
            else if (pick && !summary.count) { text = 'Choose at least one setting.'; ok = false; }
            else if (destructive) text = 'Makes the ' + names + profileWord + ' of ' + to + ' exact copies of ' + from + '\'s.';
            else text = 'Copies ' + plural(pick ? summary.count : rows.length, pick ? 'picked setting' : 'setting') + ' from ' + from + '\'s ' + names + profileWord + ' onto ' + to + '.';
        }
        var summaryEl = root.querySelector('.moonfinActionSummary');
        summaryEl.textContent = text;
        summaryEl.classList.toggle('is-danger', ok && destructive);
        summaryEl.classList.toggle('is-muted', !ok);
        var button = root.querySelector('.moonfinActionGo');
        button.disabled = !ok;
        button.classList.toggle('is-danger', destructive);
        button.textContent = isApply
            ? (destructive ? 'Reset Users To Defaults' : 'Apply Defaults')
            : (destructive ? 'Replace Their Settings' : 'Copy Settings');
    }

    function refreshDefaultsActions(view) {
        collectActiveDefaults(view);
        refreshProfileSwitcher(view);
        renderActionsCard(view, 'apply');
        renderActionsCard(view, 'copy');
    }

    function chooseActionSettings(view, kind) {
        var state = actionsState[kind];
        var entries = tickedEntries(kind);
        var rows = buildSettingRows(view, entries);
        var names = joinWithAnd(entries.map(function(entry) { return entry.label; }));
        var picked = state.pickedRows && state.pickedRows.filter(function(id) {
            return rows.some(function(row) { return row.id === id; });
        });
        return openSettingsPicker(view, {
            title: kind === 'apply' ? 'Choose defaults to apply' : 'Choose settings to copy',
            subtitle: kind === 'apply'
                ? 'From the ' + names + (entries.length > 1 ? ' profiles' : ' profile')
                : 'From ' + userName(state.from) + '\'s ' + names + (entries.length > 1 ? ' profiles' : ' profile'),
            note: kind === 'apply'
                ? 'Only settings that have a default are listed. A setting left on Not set has nothing to push.'
                : 'Only settings ' + userName(state.from) + ' has saved are listed. API keys and hidden items are never copied.',
            rows: rows,
            picked: picked && picked.length ? picked : null
        }).then(function(result) {
            if (result) {
                state.pickedRows = result;
                state.settings = 'pick';
            } else if (!state.pickedRows) {
                state.settings = 'all';
            }
            renderActionsCard(view, kind);
        });
    }

    function pickedKeys(view, kind) {
        var state = actionsState[kind];
        if (state.settings !== 'pick') return null;
        var keys = [];
        buildSettingRows(view, tickedEntries(kind)).forEach(function(row) {
            if (state.pickedRows.indexOf(row.id) !== -1) keys = keys.concat(row.keys);
        });
        return keys;
    }

    function showActionResult(view, kind, ok, text) {
        var result = view.querySelector(kind === 'apply' ? '#ApplyDefaultsResult' : '#CopySettingsResult');
        result.style.display = '';
        result.style.color = ok ? '#52b54b' : '#d9534f';
        result.textContent = text;
    }

    function runApplyDefaults(view) {
        var state = actionsState.apply;
        var on = tickedEntries('apply');
        var reset = state.mode === 'reset' && state.settings === 'all';
        var keys = pickedKeys(view, 'apply');
        var who = state.users === 'all' ? 'every user' : joinWithAnd(state.pickedUsers.map(userName));
        var message = reset
            ? 'Reset ' + who + ' to the defaults?\n\nThis permanently erases their current Moonfin settings, device profiles and tailored settings included, and replaces them with the ' + joinWithAnd(on.map(function(e) { return e.label; })) + ' defaults.'
            : 'Apply the defaults to ' + who + '?\n\nEach default you push replaces that user\'s own choice for that setting. Everything else they chose stays.';
        if (!window.confirm(message)) return;
        var userIds = state.users === 'all' ? null : state.pickedUsers.slice();
        var reload = false;

        var button = view.querySelector('#ApplyDefaultsBtn');
        button.disabled = true;
        view.querySelector('#ApplyDefaultsResult').style.display = 'none';
        loading.show();
        saveConfig(view)
            .then(function() {
                return fetch(ApiClient.serverAddress() + '/Moonfin/Admin/ApplyDefaults', {
                    method: 'POST',
                    headers: moonfinAuthHeaders(),
                    body: JSON.stringify({
                        overwrite: reset,
                        userIds: userIds,
                        profiles: on.map(function(entry) { return entry.name; }),
                        keys: keys
                    })
                });
            })
            .then(parseJsonResponse)
            .then(function(payload) {
                var users = payload.usersAffected || 0;
                showActionResult(view, 'apply', true, reset
                    ? 'Reset ' + plural(users, 'user') + '.' + (payload.orphansDeleted ? ' Removed settings for ' + plural(payload.orphansDeleted, 'deleted user') + '.' : '')
                    : 'Applied the defaults to ' + plural(users, 'user') + '.');
                reload = true;
            })
            .catch(function(error) {
                showActionResult(view, 'apply', false, error && error.message ? error.message : 'Request failed. Check the server log.');
            })
            .finally(function() {
                loading.hide();
                renderActionsCard(view, 'apply');
                // After the action's own spinner, so the reload shows its own.
                if (reload) reloadEditedUser(view, userIds);
            });
    }

    // Puts a user's settings into the defaults and saves them with the rest of the page. A setting this
    // page has no field for is left out, because nobody could see or change it here afterwards.
    // Resolves with how many that was.
    function copyIntoDefaults(view, entries, keys, replace) {
        collectActiveDefaults(view);
        var defaults = adminDefaults();
        var rows = buildSettingRows(view, entries).filter(function(row) {
            return !keys || row.keys.some(function(key) { return keys.indexOf(key) !== -1; });
        });
        var shown = rows.filter(function(row) { return row.el; });
        entries.forEach(function(entry) {
            var next = replace ? {} : Object.assign({}, defaults[entry.name]);
            shown.forEach(function(row) {
                row.keys.forEach(function(key) {
                    var value = entry.profile[key];
                    if (!isSetDefault(value)) return;
                    var sameAsGlobal = entry.name !== 'global' && canonicalJson(value) === canonicalJson(defaults.global[key]);
                    next[key] = sameAsGlobal ? null : value;
                });
            });
            defaults[entry.name] = next;
        });
        if (!defaultsState.user) populateDefaults(view, defaults[defaultsState.active]);
        refreshDefaultsActions(view);
        return saveConfig(view).then(function() {
            return rows.length - shown.length;
        }, function(error) {
            throw new Error('The defaults are filled in but not saved, so press Save to try again.' + (error && error.message ? ' ' + error.message : ''));
        });
    }

    function runCopySettings(view) {
        var state = actionsState.copy;
        var on = tickedEntries('copy');
        var replace = state.mode === 'reset' && state.settings === 'all';
        var from = userName(state.from);
        var to = joinWithAnd(state.to.map(userName));
        var toUserIds = state.to.filter(function(id) { return id !== DEFAULTS_TARGET.Id; });
        var toDefaults = state.to.indexOf(DEFAULTS_TARGET.Id) !== -1;
        var message = replace
            ? 'Replace the settings of ' + to + ' with ' + from + '\'s?\n\n' + (toUserIds.length ? 'Their own changes' : 'The defaults you set') + ' in the ' + joinWithAnd(on.map(function(e) { return e.label; })) + ' profiles are lost.'
            : 'Copy ' + from + '\'s settings onto ' + to + '?\n\nEach copied setting replaces ' + (toUserIds.length ? 'their own choice. Everything else they chose stays.' : 'the default you set for it. Your other defaults stay.');
        if (toDefaults) message += '\n\nThe new defaults are saved right away, along with any other change you made on this page.';
        if (!window.confirm(message)) return;
        var keys = pickedKeys(view, 'copy');
        var done = [];
        var leftOut = 0;

        var button = view.querySelector('#CopySettingsBtn');
        button.disabled = true;
        view.querySelector('#CopySettingsResult').style.display = 'none';
        loading.show();
        (toUserIds.length ? fetch(ApiClient.serverAddress() + '/Moonfin/Admin/CopySettings', {
            method: 'POST',
            headers: moonfinAuthHeaders(),
            body: JSON.stringify({
                fromUserId: state.from,
                toUserIds: toUserIds,
                profiles: on.map(function(entry) { return entry.name; }),
                keys: keys,
                replace: replace
            })
        }).then(parseJsonResponse).then(function(payload) {
            done.push(plural(payload.usersAffected || 0, 'user'));
        }) : Promise.resolve())
            .then(function() {
                if (!toDefaults) return;
                return copyIntoDefaults(view, on, keys, replace).then(function(count) {
                    done.push('the defaults');
                    leftOut = count;
                });
            })
            .then(function() {
                showActionResult(view, 'copy', true, 'Copied ' + from + '\'s settings to ' + joinWithAnd(done) + '.' +
                    (leftOut ? ' Left ' + plural(leftOut, 'setting') + ' out of the defaults, because this page has no default for ' + (leftOut === 1 ? 'it' : 'them') + '.' : ''));
            })
            .catch(function(error) {
                showActionResult(view, 'copy', false, (done.length ? 'Copied ' + from + '\'s settings to ' + joinWithAnd(done) + '. ' : '') +
                    (error && error.message ? error.message : 'Request failed. Check the server log.'));
            })
            .finally(function() {
                loading.hide();
                renderActionsCard(view, 'copy');
                // After the action's own spinner, so the reload shows its own.
                if (done.length && toUserIds.length) reloadEditedUser(view, toUserIds);
            });
    }

    function loadCopySource(view, userId) {
        var state = actionsState.copy;
        state.from = userId;
        state.source = null;
        state.pickedRows = null;
        state.settings = 'all';
        state.to = state.to.filter(function(id) { return id !== userId; });
        state.loading = !!userId;
        renderActionsCard(view, 'copy');
        if (!userId) return;
        fetch(ApiClient.serverAddress() + '/Moonfin/Settings/' + encodeURIComponent(userId), { headers: moonfinAuthHeaders() })
            .then(function(response) { return response.status === 404 ? null : parseJsonResponse(response); })
            .then(function(settings) {
                if (state.from !== userId) return;
                state.source = settings || {};
                state.loading = false;
                renderActionsCard(view, 'copy');
            })
            .catch(function(error) {
                if (state.from !== userId) return;
                state.loading = false;
                renderActionsCard(view, 'copy');
                showActionResult(view, 'copy', false, error && error.message ? error.message : 'Couldn\'t load that user\'s settings.');
            });
    }


    function bindDefaultsActions(view) {
        var profileSwitch = view.querySelector('#DefaultsProfileSwitch');
        if (profileSwitch && !profileSwitch.dataset.bound) {
            profileSwitch.dataset.bound = 'true';
            ['input', 'change', 'click'].forEach(function(type) {
                view.addEventListener(type, function() {
                    clearTimeout(view.__moonfinState.unsavedTimer);
                    view.__moonfinState.unsavedTimer = setTimeout(function() { refreshUnsaved(view); }, 150);
                });
            });
            profileSwitch.addEventListener('click', function(e) {
                var button = e.target.closest('.moonfinProfileBtn');
                if (button) switchDefaultsProfile(view, button.dataset.profile);
            });
            view.querySelector('#DefaultsUser').addEventListener('change', function(e) {
                e.stopPropagation();
                editDefaultsFor(view, e.target.value);
            });
            view.querySelector('[data-scope-back]').addEventListener('click', function() {
                view.querySelector('#DefaultsUser').value = '';
                editDefaultsFor(view, '');
            });
            view.querySelector('#DefaultsOnlySet').addEventListener('change', function() { applyOnlySet(view); });
            // Keeps the set counts on the profile buttons in step with the form.
            view.querySelector('.moonfinTabPanel[data-tab="defaults"]').addEventListener('change', function() {
                collectActiveDefaults(view);
                refreshProfileSwitcher(view);
            });
        }

        var actionsPanel = view.querySelector('.moonfinTabPanel[data-tab="actions"]');
        if (actionsPanel && !actionsPanel.dataset.bound) {
            actionsPanel.dataset.bound = 'true';
            actionsPanel.addEventListener('click', function(e) {
                var seg = e.target.closest('[data-seg]');
                var chip = e.target.closest('[data-chip]');
                var remove = e.target.closest('[data-remove]');
                var choose = e.target.closest('[data-choose]');
                if (seg) {
                    var kind = seg.dataset.seg.indexOf('apply') === 0 ? 'apply' : 'copy';
                    if (seg.dataset.seg === 'applyUsers') {
                        actionsState.apply.users = seg.dataset.value;
                    } else if (seg.dataset.value === 'pick') {
                        return chooseActionSettings(view, kind);
                    } else {
                        actionsState[kind].settings = 'all';
                    }
                    renderActionsCard(view, kind);
                } else if (chip) {
                    var off = actionsState[chip.dataset.chip].off;
                    off[chip.dataset.profile] = !off[chip.dataset.profile];
                    renderActionsCard(view, chip.dataset.chip);
                } else if (remove) {
                    var list = remove.dataset.remove === 'apply' ? 'pickedUsers' : 'to';
                    actionsState[remove.dataset.remove][list] = actionsState[remove.dataset.remove][list].filter(function(id) { return id !== remove.dataset.user; });
                    renderActionsCard(view, remove.dataset.remove);
                } else if (choose) {
                    chooseActionSettings(view, choose.dataset.choose);
                } else if (e.target.closest('#ApplyDefaultsBtn')) {
                    runApplyDefaults(view);
                } else if (e.target.closest('#CopySettingsBtn')) {
                    runCopySettings(view);
                }
            });
            actionsPanel.addEventListener('change', function(e) {
                var target = e.target;
                if (target.dataset.add) {
                    var state = actionsState[target.dataset.add];
                    var list = target.dataset.add === 'apply' ? 'pickedUsers' : 'to';
                    if (target.value) state[list] = state[list].concat(target.value);
                    renderActionsCard(view, target.dataset.add);
                } else if (target.id === 'CopyFromUser') {
                    loadCopySource(view, target.value);
                } else if (target.name === 'ApplyMode' || target.name === 'CopyMode') {
                    actionsState[target.name === 'ApplyMode' ? 'apply' : 'copy'].mode = target.value;
                    renderActionsCard(view, target.name === 'ApplyMode' ? 'apply' : 'copy');
                }
            });
            var actionsNav = view.querySelector('.moonfinNavItem[data-tab="actions"]');
            if (actionsNav) actionsNav.addEventListener('click', function () { refreshDefaultsActions(view); });
        }
    }

    function loadActionUsers(view) {
        if (ApiClient.getUsers) {
            ApiClient.getUsers().then(function(users) {
                actionsState.users = users || [];
                actionsState.targets = actionTargets(actionsState.users);
                var fromSelect = view.querySelector('#CopyFromUser');
                // Settings are copied from one profile, never from a whole account's.
                fromSelect.innerHTML = '<option value="">Pick a user</option>' + actionsState.targets.filter(function(target) {
                    return !target.allProfiles;
                }).map(function(target) {
                    return '<option value="' + escText(target.Id) + '">' + escText(target.Name) + '</option>';
                }).join('');
                fromSelect.value = actionsState.copy.from;
                var userSelect = view.querySelector('#DefaultsUser');
                userSelect.innerHTML = fromSelect.innerHTML;
                userSelect.options[0].textContent = 'Everyone';
                userSelect.value = defaultsState.user ? defaultsState.user.id : '';
                renderActionsCard(view, 'apply');
                renderActionsCard(view, 'copy');
            });
        }
    }

    function bindOnce(view) {
        if (view.__moonfinBound) return;
        view.__moonfinBound = true;
        view.__moonfinState = { timer: null };

        initializeAdminTabs(view);
        initializeDefaultsSubtabs(view);
        bindPosterBadgeEditor(view);
        initConnectionTests(view);

        var form = view.querySelector('#MoonfinConfigForm');
        if (form) {
            form.addEventListener('submit', function (e) {
                e.preventDefault();
                if (defaultsState.user && (e.leaving || view.querySelector('.moonfinTabPanel[data-tab="defaults"]').classList.contains('is-active'))) {
                    // The page's other changes are saved too, then the user's.
                    var editing = defaultsState.user;
                    var edits = userEdits(view);
                    saveConfig(view).then(function () {
                        // Skipped when the admin picked someone else while it saved.
                        if (defaultsState.user === editing) saveUserSettings(view, edits);
                    }).catch(function () {
                        if (defaultsState.user === editing) showDefaultsUserNote(view, 'Saving failed, so nothing was changed for ' + editing.name + '. Try again.', false);
                    });
                    return false;
                }
                // saveConfig already reported it. Swallowed so the rethrow it
                // makes for runApplyDefaults doesn't land as unhandled here.
                saveConfig(view).catch(function () {});
                return false;
            });
        }

        var themeChooseButton = view.querySelector('#AdminThemeChooseBtn');
        var themeFileInput = view.querySelector('#AdminThemeFileInput');
        var themeUploadButton = view.querySelector('#AdminThemeUploadBtn');
        var themesListContainer = view.querySelector('#AdminThemesList');

        if (themeChooseButton) {
            themeChooseButton.addEventListener('click', function () { if (themeFileInput) themeFileInput.click(); });
        }
        if (themeFileInput) {
            themeFileInput.addEventListener('change', function () {
                var file = themeFileInput.files && themeFileInput.files.length ? themeFileInput.files[0] : null;
                setSelectedThemeFileLabel(view, file);
                if (themeUploadButton) themeUploadButton.disabled = !file;
            });
        }
        if (themeUploadButton) {
            themeUploadButton.addEventListener('click', function () { uploadSelectedThemeFile(view); });
        }
        if (themesListContainer) {
            themesListContainer.addEventListener('click', function (event) {
                var download = event.target.closest('.adminThemeDownloadBtn');
                if (download) { downloadUploadedTheme(view, download.getAttribute('data-theme-id') || ''); return; }
                var button = event.target.closest('.adminThemeDeleteBtn');
                if (button) deleteUploadedTheme(view, button.getAttribute('data-theme-id') || '');
            });
        }

        bindDefaultsActions(view);

        var broadcastBtn = view.querySelector('#BroadcastMessageBtn');
        if (broadcastBtn) broadcastBtn.addEventListener('click', function () { broadcast(view); });

        var messageAudience = view.querySelector('#MessageAudience');
        if (messageAudience) {
            messageAudience.addEventListener('change', function () { toggleMessageTargets(view); });
        }

        var messageSaveBtn = view.querySelector('#MessageSaveBtn');
        if (messageSaveBtn) messageSaveBtn.addEventListener('click', function () { saveMessage(view); });

        var messageResetBtn = view.querySelector('#MessageResetBtn');
        if (messageResetBtn) messageResetBtn.addEventListener('click', function () { resetMessageForm(view); });

        var messagesListContainer = view.querySelector('#MessagesList');
        if (messagesListContainer) {
            bindRowOrder(messagesListContainer, function (from, to) { moveMessage(view, from, to); });
            messagesListContainer.addEventListener('click', function (event) {
                var editButton = event.target.closest('.moonfinMessageEditBtn');
                if (editButton) {
                    var editId = editButton.getAttribute('data-message-id') || '';
                    var cached = view.__moonfinMessagesCache || [];
                    var found = cached.filter(function (item) {
                        return (item.Id || item.id) === editId;
                    })[0];
                    if (found) editMessage(view, found);
                    return;
                }

                var deleteButton = event.target.closest('.moonfinMessageDeleteBtn');
                if (deleteButton) deleteMessage(view, deleteButton.getAttribute('data-message-id') || '');
            });
        }

        var mdblistTestBtn = view.querySelector('#MdblistTestKeyBtn');
        if (mdblistTestBtn) mdblistTestBtn.addEventListener('click', function () { testMdblistKey(view); });

        var mdblistClearCacheBtn = view.querySelector('#MdblistClearCacheBtn');
        if (mdblistClearCacheBtn) mdblistClearCacheBtn.addEventListener('click', function () { clearMdblistCache(view); });

        var animeDiagBtn = view.querySelector('#AnimeMarkerDiagBtn');
        if (animeDiagBtn) animeDiagBtn.addEventListener('click', function () { loadAnimeMarkerDiagnostics(view); });

        var animeClearBtn = view.querySelector('#AnimeMarkerClearBtn');
        if (animeClearBtn) animeClearBtn.addEventListener('click', function () { clearAnimeMarkerCache(view); });

        var animePreviewBtn = view.querySelector('#AnimeMarkerPreviewBtn');
        if (animePreviewBtn) animePreviewBtn.addEventListener('click', function () { previewAnimeMarkers(view); });

        var animeFetchBtn = view.querySelector('#AnimeMarkerFetchBtn');
        if (animeFetchBtn) animeFetchBtn.addEventListener('click', function () { fetchAnimeMarkersNow(view); });

        var animePreviewInput = view.querySelector('#AnimeMarkerPreviewName');
        if (animePreviewInput) {
            animePreviewInput.addEventListener('keydown', function (event) {
                if (event.key === 'Enter') {
                    event.preventDefault();
                    previewAnimeMarkers(view);
                }
            });
        }

        var animeLogBtn = view.querySelector('#AnimeMarkerLogBtn');
        if (animeLogBtn) animeLogBtn.addEventListener('click', function () { loadAnimeMarkerLog(view); });

        view.querySelector('#ReprovisionWebhookBtn').addEventListener('click', function () { reprovisionWebhook(view); });
        view.querySelector('#MoonfinRestoreConfigBtn').addEventListener('click', function () { restoreConfigFromBackup(view); });

        var animeClearLogBtn = view.querySelector('#AnimeMarkerClearLogBtn');
        if (animeClearLogBtn) animeClearLogBtn.addEventListener('click', function () { clearAnimeMarkerLog(view); });
    }

    function View(view, params) {
        BaseView.apply(this, arguments);
        bindOnce(view);
    }

    Object.assign(View.prototype, BaseView.prototype);

    View.prototype.onResume = function (options) {
        BaseView.prototype.onResume.apply(this, arguments);
        var view = this.view;
        openView = view;
        savedForm = null;
        clearSelectedThemeFile(view);
        setThemeUploadResult(view, '', '');
        loadAdminThemesList(view);
        // The user list must be there before the form can preselect targets on edit.
        loadMessageTargetUsers(view).then(function () {
            resetMessageForm(view);
            loadMessagesList(view);
        });
        loadAdminPins(view);
        loadWatchPartyRooms(view);
        updateDownloadsTabVisibility(view);
        loadConfigBackupStatus(view);
        loadConfig(view);
        loadActionUsers(view);
    };

    View.prototype.onPause = function () {
        var view = this.view;
        offerSave(view);
        openView = null;
        if (view.__moonfinState && view.__moonfinState.timer) {
            clearInterval(view.__moonfinState.timer);
            view.__moonfinState.timer = null;
        }
        clearInterval(view.__moonfinState.downloadsTabTimer);
        view.__moonfinState.downloadsTabTimer = null;
        BaseView.prototype.onPause.apply(this, arguments);
    };

    return View;
});
