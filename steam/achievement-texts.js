// Replaces achievement names and descriptions inside Steam's own interface (its SharedJSContext) with the texts it is
// given, matched by the achievement's API name. The app's Millennium plugin loads it, and the classic mode evaluates it
// over Steam's debug port; evaluating it again keeps the hooks already in place, while the hooks of another version of it
// go, so an update of the app needs no restart of Steam. Its value is which hooks are in place.
(function achievementTexts() {
  const source = String(achievementTexts);
  if (window.__achievementTexts?.source === source) {
    return window.__achievementTexts.install();
  }
  window.__achievementTexts?.uninstall?.();

  const originals = [];
  // A hook whose rewriting failed once leaves Steam's texts alone for the rest of the session.
  const failed = { achievements: false, notifications: false };
  // The client's own achievement service and a toast name no language: both are in the interface's, which the context's
  // address names.
  const interfaceLanguage = new URLSearchParams(window.location.search).get('LANGUAGE');
  // The app and language of an achievement view's request, by method: since Steam's update of 16 December 2026 the
  // library asks the client's own service first and the servers' Player service only when that has nothing.
  const achievementRequests = new Map([
    ['Achievements.GetGameAchievements#1', (body) => [body.gameid(), interfaceLanguage]],
    ['Player.GetGameAchievements#1', (body) => [body.appid(), body.language()]],
  ]);
  const state = {
    source,
    texts: {},
    language: '',
    refresh: null,
    hooks: { achievements: false, notifications: false },

    /**
     * Replaces the texts to show.
     * @param {Record<string, Record<string, [string | null, string | null]>>} texts Name and description by app id, then by API name.
     * @param {string} language The Steam API language the texts are in, such as "polish".
     */
    setTexts(texts, language) {
      state.texts = texts;
      state.language = language;
    },

    /** Places the hooks that are not in place yet and returns which are. */
    install() {
      state.hooks.achievements ||= !failed.achievements && hookAchievementViews();
      state.hooks.notifications ||= !failed.notifications && hookUnlockToasts();
      return { ...state.hooks };
    },

    /** Puts every wrapped function back and forgets the texts. */
    uninstall() {
      for (const [owner, name, original] of originals.splice(0).reverse()) {
        owner[name] = original;
      }
      delete window.__achievementTexts;
    },
  };

  function wrap(owner, name, makeReplacement) {
    const original = owner[name];
    owner[name] = makeReplacement(original);
    originals.push([owner, name, original]);
  }

  function textsOf(appId, language) {
    return language === state.language ? state.texts[String(appId)] : undefined;
  }

  // A Steam update may change what Steam's messages hold; Steam then shows its own texts, and the hook says it is blocked.
  function rewrite(hook, change) {
    if (failed[hook]) return;
    try {
      change();
    } catch {
      failed[hook] = true;
      state.hooks[hook] = false;
    }
  }

  // A refresh that never settles must not hold a view back, which then shows the texts loaded so far.
  async function refreshed() {
    if (!state.refresh) return;
    let timer;
    await Promise.race([state.refresh(), new Promise((resolve) => (timer = setTimeout(resolve, 3000)))]);
    clearTimeout(timer);
  }

  async function sendTranslated(send, requestedOf, request) {
    await refreshed();
    const response = await send();
    rewrite('achievements', () => {
      const texts = textsOf(...requestedOf(request.Body()));
      if (!texts || response.GetEResult() !== 1) return;
      // Every text is found before any is set, so a message Steam changed is left as it came.
      const found = response.Body().achievements().map((achievement) => [achievement, texts[achievement.internal_name()] ?? []]);
      for (const [achievement, [name, description]] of found) {
        if (name) achievement.set_localized_name(name);
        if (description) achievement.set_localized_desc(description);
      }
    });
    return response;
  }

  // Steam's interface is made of ES modules since its update of 16 December 2026, so its services cannot be reached from
  // outside. The hook wraps the two transports they send through instead, which Steam keeps reachable from window: the
  // connection manager's and the client's own WebUI transport, which the text filter holds. Other requests pass as sent.
  function hookAchievementViews() {
    const transports = [window.cm?.GetServiceTransport?.(), window.SteamUIStore?.m_textFilterStore?.m_WebUIServiceTransport];
    if (!transports.every((transport) => typeof transport?.SendMsg === 'function')) return false;
    for (const transport of transports) {
      wrap(transport, 'SendMsg', (original) => function (...args) {
        const requestedOf = achievementRequests.get(args[0]);
        const send = () => original.apply(this, args);
        return requestedOf ? sendTranslated(send, requestedOf, args[1]) : send();
      });
    }
    return true;
  }

  // Every unlock toast, on the desktop and in a game's overlay, passes the notification store's BShowToast with its message
  // decoded; the store's steps before it are bound to the store, so an instance cannot replace them.
  function hookUnlockToasts() {
    const store = window.NotificationStore;
    if (typeof store?.BShowToast !== 'function') return false;
    wrap(store, 'BShowToast', (original) => function (...args) {
      const message = args[1]?.data;
      if (message?.getClassName?.() === 'CClientNotificationAchievement') {
        rewrite('notifications', () => {
          const [name, description] = textsOf(message.appid(), interfaceLanguage)?.[message.achievement_id()] ?? [];
          if (name) message.set_name(name);
          if (description) message.set_description(description);
        });
      }
      return original.apply(this, args);
    });
    return true;
  }

  window.__achievementTexts = state;
  return state.install();
})();
