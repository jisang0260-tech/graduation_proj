// 버튼과 확장 아이콘이 같은 수집 함수를 사용한다. 로드만으로 서버에 전송하지 않는다.
globalThis.collectTrustLensReviews = async () => {
  const page = new URL(location.href);
  if (!/(^|\.)coupang\.com$/.test(page.hostname) || !/^\/vp\/products\/\d+/.test(page.pathname)) {
    throw new Error("쿠팡 상품 페이지에서 실행해주세요.");
  }
  // 리뷰 링크가 있으면 열고, 리뷰 영역으로 이동해 지연 로딩을 유도한다.
  document.querySelector('a[href="#sdpReview"]')?.click();
  document.querySelector("#sdpReview")?.scrollIntoView({block: "start"});
  const read = () => [...document.querySelectorAll("#sdpReview article")]
    .map((article) => article.querySelector('span[translate="no"]')?.innerText.trim()).filter(Boolean);
  let bodies = read();
  // 현재 페이지에 리뷰가 늦게 나타나는 경우 최대 8초 기다린다.
  for (let attempt = 0; !bodies.length && attempt < 32; attempt++) {
    await new Promise((resolve) => setTimeout(resolve, 250));
    bodies = read();
  }
  const reviews = [...new Set(bodies)].slice(0, 10).map((body) => ({body: body.slice(0, 2000)}));
  if (!reviews.length) throw new Error("리뷰를 읽지 못했습니다. 상품평 영역에 리뷰가 있는지 확인해주세요.");
  // 작성자 이름, 쿠키, 페이지 HTML 전체는 보내지 않는다.
  return {site: "coupang", productId: page.pathname.match(/\/products\/(\d+)/)[1], reviews};
};
