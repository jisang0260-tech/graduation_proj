// 상품 페이지에 버튼을 붙인다. 확장 아이콘에서 재주입해도 한 번만 설치한다.
(() => {
  if (globalThis.trustLensInstalled) return;
  globalThis.trustLensInstalled = true;
  const host = document.createElement("div");
  host.id = "trustlens-panel";
  const panel = host.attachShadow({mode: "open"});
  panel.innerHTML = `
    <style>
      :host { position:fixed; right:24px; bottom:24px; z-index:2147483647; }
      section { width:260px; padding:16px; border:1px solid #dbe3ed; border-radius:12px;
        background:white; box-shadow:0 4px 20px #0002; color:#182b3e; font:14px/1.5 system-ui,sans-serif; }
      strong { display:block; margin-bottom:10px; }
      button { width:100%; padding:10px; border:0; border-radius:7px; color:white; background:#245cb7;
        font:inherit; cursor:pointer; } button:disabled { opacity:.55; cursor:wait; }
      p { margin:10px 0 0; white-space:pre-line; overflow-wrap:anywhere; }
    </style>
    <section aria-label="TrustLens"><strong>TrustLens</strong><button type="button">분석 요청</button>
      <p role="status" aria-live="polite">현재 페이지의 리뷰 최대 10개를 저장합니다.</p></section>`;
  document.body.append(host);
  const button = panel.querySelector("button");
  const status = panel.querySelector("p");
  let busy = false;

  async function run() {
    if (busy) return {ok: false, busy: true};
    busy = true;
    button.disabled = true;
    try {
      status.textContent = "리뷰를 읽고 있어요…";
      const payload = await globalThis.collectTrustLensReviews();
      status.textContent = `${payload.reviews.length}개 리뷰를 저장하고 있어요…`;
      const result = await chrome.runtime.sendMessage({type: "STORE_REVIEWS", payload});
      if (!result?.ok) throw new Error(result?.error || "저장 응답을 받지 못했습니다.");
      status.textContent = `${result.reviewCount}개 저장 완료\n저장 ID: ${result.recordId}`;
      return result;
    } catch (error) {
      status.textContent = error.message;
      return {ok: false, error: error.message};
    } finally {
      busy = false;
      button.disabled = false;
    }
  }
  button.addEventListener("click", run);
  chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
    if (message?.type !== "RUN_TRUSTLENS") return;
    run().then(sendResponse);
    return true;
  });
})();
