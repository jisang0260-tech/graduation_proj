const urlInput = document.getElementById("storeUrl");
const button = document.getElementById("save");
const status = document.getElementById("status");

// API 주소는 이 브라우저에만 저장한다. AWS 접근 키는 필요 없다.
chrome.storage.local.get("storeUrl").then((data) => { urlInput.value = data.storeUrl || ""; });

button.addEventListener("click", async () => {
  button.disabled = true;
  try {
    if (!urlInput.value.trim()) throw new Error("배포 결과의 StoreUrl을 먼저 입력해주세요.");
    await chrome.storage.local.set({storeUrl: urlInput.value.trim()});
    status.textContent = "리뷰를 추출하고 있어요…";
    const [tab] = await chrome.tabs.query({active: true, currentWindow: true});
    const [injection] = await chrome.scripting.executeScript({target: {tabId: tab.id}, files: ["collector.js"]});
    if (!injection?.result) throw new Error("리뷰를 추출하지 못했습니다. 쿠팡 상품 페이지와 리뷰 영역을 확인해주세요.");
    status.textContent = `${injection.result.reviews.length}개 리뷰를 저장하고 있어요…`;
    const result = await chrome.runtime.sendMessage({type: "STORE_REVIEWS", payload: injection.result});
    if (!result?.ok) throw new Error(result?.error || "저장 응답을 받지 못했습니다.");
    status.textContent = `${result.reviewCount}개 저장 완료\n저장 ID: ${result.recordId}`;
  } catch (error) {
    status.textContent = error.message;
  } finally {
    button.disabled = false;
  }
});
