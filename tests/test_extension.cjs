// Node 표준 모듈만 사용한다. Chrome API와 네트워크는 모의 객체로 대체한다.
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const source = (file) => fs.readFileSync(path.join(__dirname, "../extension", file), "utf8");

function collect(bodies, url = "https://www.coupang.com/vp/products/123") {
  const document = {querySelectorAll: (selector) => {
    assert.equal(selector, "#sdpReview article");
    return bodies.map((body) => ({querySelector: (selector) => {
      assert.equal(selector, 'span[translate="no"]');
      return body === null ? null : {innerText: body};
    }}));
  }};
  return JSON.parse(JSON.stringify(vm.runInNewContext(source("collector.js"), {document, location: {href: url}, URL})));
}

function background(storeUrl, fetch) {
  let listener;
  const chrome = {
    runtime: {getURL: (file) => `chrome-extension://test/${file}`, onMessage: {addListener: (fn) => { listener = fn; }}},
    storage: {local: {get: async () => ({storeUrl})}},
  };
  vm.runInNewContext(source("background.js"), {chrome, fetch, URL, AbortSignal});
  return (payload) => new Promise((resolve) => {
    assert.equal(listener({type: "STORE_REVIEWS", payload}, {url: "chrome-extension://test/popup.html"}, resolve), true);
  });
}

test("collector keeps review text, removes empty/duplicates, and caps count/length", () => {
  const input = [null, " ", " 반복 리뷰 ", "반복 리뷰", "가".repeat(2100), ...Array.from({length: 15}, (_, i) => `리뷰 ${i}`)];
  const result = collect(input);
  assert.equal(result.reviews.length, 10);
  assert.equal(result.reviews[0].body, "반복 리뷰");
  assert.equal(result.reviews[1].body.length, 2000);
  assert.deepEqual(Object.keys(result.reviews[0]), ["body"]);
  assert.equal(result.productId, "123");
});

test("collector refuses other sites and pages without rendered reviews", () => {
  assert.throws(() => collect(["sample"], "https://coupang.com.evil.test/vp/products/123"));
  assert.throws(() => collect(["sample"], "https://www.coupang.com/"));
  assert.throws(() => collect([]));
});

test("collected payload is posted as JSON and saved ID reaches the popup", async () => {
  const payload = collect(["사용 경험"]);
  let sent;
  const send = background("https://abc123.execute-api.ap-northeast-2.amazonaws.com/dom", async (url, options) => {
    sent = {url, options};
    return {ok: true, json: async () => ({recordId: "saved-id", reviewCount: 1})};
  });
  const result = await send(payload);
  assert.equal(sent.options.method, "POST");
  assert.equal(sent.options.headers["Content-Type"], "application/json");
  assert.deepEqual(JSON.parse(sent.options.body), payload);
  assert.equal(result.recordId, "saved-id");
  assert.equal(result.ok, true);
});

test("HTTP errors are returned to the popup", async () => {
  const send = background("https://abc123.execute-api.ap-northeast-2.amazonaws.com/dom", async () => ({ok: false, status: 500, json: async () => ({error: "DB 저장 실패"})}));
  const result = await send(collect(["sample"]));
  assert.equal(result.ok, false);
  assert.equal(result.error, "DB 저장 실패");
});

test("wrong API URLs are rejected before sending reviews", async () => {
  for (const url of ["https://example.com/dom", "https://abc123.execute-api.ap-northeast-2.amazonaws.com/wrong", "http://abc123.execute-api.ap-northeast-2.amazonaws.com/dom"]) {
    const send = background(url, () => { throw new Error("must not fetch"); });
    const result = await send(collect(["sample"]));
    assert.equal(result.ok, false);
    assert.notEqual(result.error, "must not fetch");
  }
});
