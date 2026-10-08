// Chrome API와 서버는 모의 객체로 대체한다. Node 표준 모듈만 사용한다.
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const source = (file) => fs.readFileSync(path.join(__dirname, "../extension", file), "utf8");
const productUrl = "https://www.coupang.com/vp/products/123";
const apiUrl = "https://qlt6om8zyl.execute-api.ap-northeast-2.amazonaws.com/dom";

function collector(bodies, url = productUrl) {
  const operations = [];
  const document = {
    querySelector: (selector) => selector.startsWith("a[") ? {click: () => operations.push("open")} : {scrollIntoView: () => operations.push("scroll")},
    querySelectorAll: (selector) => {
      assert.equal(selector, "#sdpReview article");
      const values = typeof bodies === "function" ? bodies() : bodies;
      return values.map((body) => ({querySelector: (selector) => {
        assert.equal(selector, 'span[translate="no"]');
        return body === null ? null : {innerText: body};
      }}));
    },
  };
  const context = vm.createContext({document, location: {href: url}, URL, setTimeout: (fn) => fn()});
  vm.runInContext(source("collector.js"), context);
  return {operations, collect: async () => JSON.parse(JSON.stringify(await context.collectTrustLensReviews()))};
}

function background(fetch, sendToTab = async () => ({ok: true, recordId: "saved-id", reviewCount: 2})) {
  let listener, onClicked;
  const operations = [];
  const chrome = {
    runtime: {onMessage: {addListener: (fn) => { listener = fn; }}},
    scripting: {executeScript: async (details) => operations.push({inject: details})},
    tabs: {sendMessage: async (id, message) => { operations.push({message}); return sendToTab(id, message); }},
    action: {
      onClicked: {addListener: (fn) => { onClicked = fn; }},
      setBadgeText: async (details) => operations.push({badge: details}),
      setTitle: async (details) => operations.push({title: details}),
    },
  };
  const context = vm.createContext({chrome, fetch, URL, AbortSignal});
  context.importScripts = (file) => vm.runInContext(source(file), context);
  vm.runInContext(source("background.js"), context);
  return {
    operations, click: onClicked, listener,
    send: (payload) => new Promise((resolve) => {
      assert.equal(listener({type: "STORE_REVIEWS", payload}, {tab: {id: 1}, url: productUrl}, resolve), true);
    }),
  };
}

test("collector removes empty/duplicate text and caps count/length", async () => {
  const input = [null, " ", " 반복 리뷰 ", "반복 리뷰", "가".repeat(2100), ...Array.from({length: 15}, (_, i) => `리뷰 ${i}`)];
  const result = await collector(input).collect();
  assert.equal(result.reviews.length, 10);
  assert.equal(result.reviews[0].body, "반복 리뷰");
  assert.equal(result.reviews[1].body.length, 2000);
  assert.deepEqual(Object.keys(result.reviews[0]), ["body"]);
  assert.equal(result.productId, "123");
});

test("collector refuses other sites and missing review DOM", async () => {
  await assert.rejects(collector(["sample"], "https://coupang.com.evil.test/vp/products/123").collect());
  await assert.rejects(collector(["sample"], "https://www.coupang.com/").collect());
  await assert.rejects(collector([]).collect());
});

test("collector opens reviews only on demand and waits for late DOM", async () => {
  let reads = 0;
  const model = collector(() => ++reads < 3 ? [] : ["늦게 로드된 리뷰"]);
  assert.equal(reads, 0);
  assert.deepEqual(model.operations, []);
  assert.equal((await model.collect()).reviews[0].body, "늦게 로드된 리뷰");
  assert.deepEqual(model.operations, ["open", "scroll"]);
});

test("review JSON is sent to the configured deployed API", async () => {
  const payload = await collector(["사용 경험"]).collect();
  let sent;
  const model = background(async (url, options) => {
    sent = {url, options};
    return {ok: true, json: async () => ({recordId: "saved-id", reviewCount: 1})};
  });
  const result = await model.send(payload);
  assert.equal(sent.url, apiUrl);
  assert.equal(sent.options.method, "POST");
  assert.equal(sent.options.headers["Content-Type"], "application/json");
  assert.deepEqual(JSON.parse(sent.options.body), payload);
  assert.equal(result.recordId, "saved-id");
  assert.equal(result.ok, true);
});

test("HTTP failure returns an error instead of a saved result", async () => {
  const model = background(async () => ({ok: false, status: 500, json: async () => ({error: "DB 저장 실패"})}));
  const result = await model.send(await collector(["sample"]).collect());
  assert.equal(result.ok, false);
  assert.equal(result.error, "DB 저장 실패");
});

test("unrelated pages cannot submit review messages", () => {
  let sent = false;
  const model = background(async () => { sent = true; });
  for (const sender of [{url: productUrl}, {tab: {id: 1}, url: "https://example.com"}]) {
    assert.equal(model.listener({type: "STORE_REVIEWS", payload: {}}, sender, () => {}), undefined);
  }
  assert.equal(sent, false);
});

test("toolbar click injects the page button and immediately requests execution", async () => {
  const model = background(() => {});
  await model.click({id: 1, url: productUrl});
  assert.deepEqual(Array.from(model.operations[0].inject.files), ["collector.js", "content.js"]);
  assert.equal(model.operations[1].message.type, "RUN_TRUSTLENS");
  assert.equal(model.operations[2].badge.text, "2");
});

test("toolbar reports errors for unsupported pages without injection", async () => {
  const model = background(() => {});
  await model.click({id: 1, url: "https://example.com"});
  assert.equal(model.operations.some((operation) => operation.inject), false);
  assert.equal(model.operations[0].badge.text, "ERR");
});

test("busy toolbar response does not trigger another injection or error badge", async () => {
  const model = background(() => {}, async () => ({ok: false, busy: true}));
  await model.click({id: 1, url: productUrl});
  assert.equal(model.operations.length, 2);
});
