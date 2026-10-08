importScripts("config.js"); // 주소는 미리 설정한다. 실행할 때 입력할 필요 없다.

function isProductPage(url) {
  try {
    const page = new URL(url);
    return page.protocol === "https:" && /(^|\.)coupang\.com$/.test(page.hostname)
      && /^\/vp\/products\/\d+/.test(page.pathname);
  } catch { return false; }
}

// 상품 페이지에서 추출한 JSON을 서버로 보내고, 저장 결과를 같은 탭에 돌려준다.
chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  if (message?.type !== "STORE_REVIEWS" || !sender.tab || !isProductPage(sender.url)) return;
  (async () => {
    const response = await fetch(STORE_URL, {
      method: "POST", headers: {"Content-Type": "application/json"},
      body: JSON.stringify(message.payload), signal: AbortSignal.timeout(20000),
    });
    const data = await response.json();
    if (!response.ok) throw new Error(data.error || `저장 요청 실패 (${response.status})`);
    if (!data.recordId || !Number.isInteger(data.reviewCount)) throw new Error("저장 응답 형식이 맞지 않습니다.");
    return data;
  })().then((data) => sendResponse({ok: true, ...data}))
    .catch((error) => sendResponse({ok: false, error: error.message}));
  return true; // 비동기 서버 응답을 기다린다.
});

// 팝업 없이 확장 아이콘 클릭 즉시 실행한다. 기존에 열어 둔 탭에도 UI를 주입한다.
chrome.action.onClicked.addListener(async (tab) => {
  try {
    if (!isProductPage(tab.url)) throw new Error("쿠팡 상품 페이지에서 실행해주세요.");
    await chrome.scripting.executeScript({target: {tabId: tab.id}, files: ["collector.js", "content.js"]});
    const result = await chrome.tabs.sendMessage(tab.id, {type: "RUN_TRUSTLENS"});
    if (result.busy) return; // 처리 중 재클릭은 새 저장을 만들지 않는다.
    await chrome.action.setBadgeText({tabId: tab.id, text: result.ok ? String(result.reviewCount) : "ERR"});
    await chrome.action.setTitle({tabId: tab.id, title: result.ok ? `${result.reviewCount}개 저장 완료` : result.error});
  } catch (error) {
    await chrome.action.setBadgeText({tabId: tab.id, text: "ERR"});
    await chrome.action.setTitle({tabId: tab.id, title: error.message});
  }
});
