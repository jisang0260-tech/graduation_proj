// 서버 전송은 DOM을 읽는 코드와 분리해 확장 프로그램의 service worker에서 실행한다.
chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  if (message.type !== "STORE_REVIEWS") return;
  // 이 확장 프로그램의 팝업에서 보낸 요청만 받는다.
  if (sender.url !== chrome.runtime.getURL("popup.html")) return;
  (async () => {
    const {storeUrl} = await chrome.storage.local.get("storeUrl");
    const url = new URL(storeUrl);
    if (url.protocol !== "https:" || !/^[a-z0-9]+\.execute-api\.ap-northeast-2\.amazonaws\.com$/.test(url.hostname)
        || url.pathname !== "/dom" || url.search || url.hash || url.username || url.password) {
      throw new Error("배포 결과의 서울 리전 StoreUrl을 그대로 입력해주세요.");
    }
    const response = await fetch(url.href, {
      method: "POST",
      headers: {"Content-Type": "application/json"},
      body: JSON.stringify(message.payload),
      signal: AbortSignal.timeout(20000),
    });
    const data = await response.json();
    if (!response.ok) throw new Error(data.error || `저장 요청 실패 (${response.status})`);
    if (!data.recordId || !Number.isInteger(data.reviewCount)) throw new Error("저장 응답 형식이 맞지 않습니다.");
    return data;
  })().then((data) => sendResponse({ok: true, ...data}))
    .catch((error) => sendResponse({ok: false, error: error.message}));
  return true; // 서버 응답을 받은 뒤 sendResponse를 실행한다.
});
