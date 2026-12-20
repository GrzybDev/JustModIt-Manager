import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import vm from 'node:vm';

const hook = readFileSync(new URL('./achievement-texts.js', import.meta.url), 'utf8');

function achievement(internalName, name, description) {
  const fields = { internalName, name, description };
  return {
    internal_name: () => fields.internalName,
    localized_name: () => fields.name,
    localized_desc: () => fields.description,
    set_localized_name: (value) => (fields.name = value),
    set_localized_desc: (value) => (fields.description = value),
  };
}

class Notification {
  constructor(fields) {
    Object.assign(this, fields);
  }

  getClassName() {
    return 'CClientNotificationAchievement';
  }

  appid() {
    return this.app;
  }

  achievement_id() {
    return this.id;
  }

  name() {
    return this.title;
  }

  description() {
    return this.text;
  }

  set_name(value) {
    this.title = value;
  }

  set_description(value) {
    this.text = value;
  }
}

class WebUITransport {
  constructor(respond) {
    this.respond = respond;
  }

  SendMsg(method, request) {
    return Promise.resolve(this.respond(method, request));
  }
}

const request = (body) => ({ Body: () => body });

// A Steam-like interface: the connection manager's transport for the servers' services, the client's WebUI transport
// held by the text filter, and a notification store whose step before the toast is bound, as Steam's are.
function steam(language = 'polish') {
  const list = { current: null };
  const respond = () => {
    const achievements = list.current ?? [achievement('FIRST', 'First steps', 'Finish the tutorial'), achievement('SECRET', 'Secret', 'Find it')];
    return { GetEResult: () => 1, Body: () => ({ achievements: () => achievements }) };
  };
  const cm = { SendMsg: (method) => Promise.resolve(respond(method)) };
  const client = new WebUITransport(respond);
  const store = {
    BShowToast: (type) => type.showToast,
  };
  Object.defineProperty(store, 'OnNotification', {
    value: function (data) {
      const notification = { eType: 5, data };
      return this.BShowToast({ showToast: true }, notification) ? notification : null;
    }.bind(store),
  });
  const context = vm.createContext({
    setTimeout,
    clearTimeout,
    URLSearchParams,
    location: { search: `?LOCAL_HOSTNAME=pc&LANGUAGE=${language}` },
    cm: { GetServiceTransport: () => cm },
    SteamUIStore: { m_textFilterStore: { m_WebUIServiceTransport: client } },
    NotificationStore: store,
  });
  context.window = context;
  return {
    context,
    list,
    cm,
    client,
    store,
    library: (appid, inLanguage) => cm.SendMsg('Player.GetGameAchievements#1', request({ appid: () => appid, language: () => inLanguage })),
    local: (appid) => client.SendMsg('Achievements.GetGameAchievements#1', request({ gameid: () => String(appid) })),
    toast: (app, id) => store.OnNotification(new Notification({ app, id, title: 'First steps', text: 'Finish the tutorial' })).data,
    run: () => vm.runInContext(hook, context),
  };
}

const texts = { 400: { FIRST: ['Pierwsze kroki', 'Ukończ samouczek'], SECRET: ['Sekret', null] } };
const shown = (response) => response.Body().achievements().map((a) => [a.localized_name(), a.localized_desc()]);

test('replaces texts in both achievement services and unlock toasts, and only for the translation language and app', async () => {
  const { context, library, local, toast, run } = steam();
  assert.deepEqual({ ...run() }, { achievements: true, notifications: true });
  context.__achievementTexts.setTexts(texts, 'polish');

  const translated = [['Pierwsze kroki', 'Ukończ samouczek'], ['Sekret', 'Find it']];
  assert.deepEqual(shown(await local(400)), translated);
  assert.deepEqual(shown(await library(400, 'polish')), translated);
  assert.equal(shown(await library(400, 'german'))[0][0], 'First steps');
  assert.equal(shown(await local(401))[0][0], 'First steps');

  const unlocked = toast(400, 'FIRST');
  assert.deepEqual([unlocked.name(), unlocked.description()], ['Pierwsze kroki', 'Ukończ samouczek']);
  assert.equal(toast(401, 'FIRST').name(), 'First steps');
});

test('leaves the client\'s own service and toasts alone when Steam shows another language', async () => {
  const { context, local, toast, run } = steam('english');
  run();
  context.__achievementTexts.setTexts(texts, 'polish');
  assert.equal(shown(await local(400))[0][0], 'First steps');
  assert.equal(toast(400, 'FIRST').name(), 'First steps');
});

test('passes every other request through as Steam sent it', () => {
  const { cm, client, run } = steam();
  const sent = Promise.resolve('owned games');
  cm.SendMsg = () => sent;
  client.respond = () => 'friends';
  run();
  assert.equal(cm.SendMsg('Player.GetOwnedGames#1', request({})), sent);
  return client.SendMsg('FriendsList.GetFriendsList#1', request({})).then((answer) => assert.equal(answer, 'friends'));
});

test('pulls the newest texts before a view when a source is set', async () => {
  const { context, library, run } = steam();
  run();
  context.__achievementTexts.refresh = async () => context.__achievementTexts.setTexts(texts, 'polish');
  assert.equal(shown(await library(400, 'polish'))[0][0], 'Pierwsze kroki');
});

test('a refresh that never settles holds a view back only briefly', { timeout: 1000 }, async () => {
  const { context, local, run } = steam();
  context.setTimeout = (resolve) => resolve();
  run();
  context.__achievementTexts.setTexts(texts, 'polish');
  context.__achievementTexts.refresh = () => new Promise(() => {});
  assert.equal(shown(await local(400))[0][0], 'Pierwsze kroki');
});

test('leaves what Steam changed as it came and says the hooks are blocked', async () => {
  const { context, list, local, toast, run } = steam();
  run();
  context.__achievementTexts.setTexts(texts, 'polish');
  const renamed = { ...achievement('FIRST', 'First steps', 'Finish the tutorial'), internal_name: undefined };
  list.current = [achievement('SECRET', 'Secret', 'Find it'), renamed];
  const appid = Notification.prototype.appid;
  Notification.prototype.appid = undefined;
  try {
    assert.deepEqual(shown(await local(400)).map(([name]) => name), ['Secret', 'First steps']);
    assert.equal(toast(400, 'FIRST').name(), 'First steps');
  } finally {
    Notification.prototype.appid = appid;
  }
  assert.deepEqual({ ...context.__achievementTexts.install() }, { achievements: false, notifications: false });
});

test('running again keeps one hook, and uninstalling puts Steam back', () => {
  const { context, cm, client, store, run } = steam();
  const originals = [cm.SendMsg, client.SendMsg, store.BShowToast];
  run();
  const wrapped = [cm.SendMsg, client.SendMsg, store.BShowToast];
  run();
  assert.deepEqual([cm.SendMsg, client.SendMsg, store.BShowToast], wrapped);

  context.__achievementTexts.uninstall();
  assert.deepEqual([cm.SendMsg, client.SendMsg, store.BShowToast], originals);
  assert.equal(context.__achievementTexts, undefined);
});

test('a hook left by another version of the script goes, so an update of the app works without restarting Steam', async () => {
  const { context, cm, library, run } = steam();
  const original = cm.SendMsg;
  let uninstalled = 0;
  context.__achievementTexts = {
    install: () => ({ achievements: false, notifications: false }),
    uninstall() {
      uninstalled++;
      delete context.__achievementTexts;
    },
  };

  assert.deepEqual({ ...run() }, { achievements: true, notifications: true });
  assert.equal(uninstalled, 1);
  context.__achievementTexts.setTexts(texts, 'polish');
  assert.equal(shown(await library(400, 'polish'))[0][0], 'Pierwsze kroki');

  context.__achievementTexts.uninstall();
  assert.equal(cm.SendMsg, original);
});

test('changes nothing until Steam has both transports and the notification store', () => {
  const { context, cm, run } = steam();
  const { SteamUIStore, NotificationStore } = context;
  delete context.SteamUIStore;
  delete context.NotificationStore;
  const original = cm.SendMsg;
  assert.deepEqual({ ...run() }, { achievements: false, notifications: false });
  assert.equal(cm.SendMsg, original);

  Object.assign(context, { SteamUIStore, NotificationStore });
  assert.deepEqual({ ...context.__achievementTexts.install() }, { achievements: true, notifications: true });
});
