// 클릭한 쿠팡 페이지에만 주입된다. 페이지에 로드된 리뷰 본문만 수집한다.
(() => {
  const page = new URL(location.href);
  if (!/(^|\.)coupang\.com$/.test(page.hostname) || !/^\/vp\/products\/\d+/.test(page.pathname)) {
    throw new Error("쿠팡 상품 페이지에서 실행해주세요.");
  }
  // 이전에 확인한 리뷰 DOM 구조. 사이트 구조가 바뀌면 이 선택자를 수정한다.
  const bodies = [...document.querySelectorAll("#sdpReview article")]
    .map((article) => article.querySelector('span[translate="no"]')?.innerText.trim())
    .filter(Boolean);
  const reviews = [...new Set(bodies)].slice(0, 10).map((body) => ({body: body.slice(0, 2000)}));
  if (!reviews.length) throw new Error("리뷰 영역을 열고 리뷰가 표시된 다음 다시 눌러주세요.");
  // 작성자 이름, 쿠키, 페이지 HTML 전체는 보내지 않는다.
  return {site: "coupang", productId: page.pathname.match(/\/products\/(\d+)/)[1], reviews};
})();
