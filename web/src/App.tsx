import { useEffect, useState } from "react";
import { AppBar, Container, SkipLink } from "@stylhero/ui";
import { CatalogPage } from "./catalog/CatalogPage";
import { ProductPage } from "./catalog/ProductPage";

// Two screens for now, picked by ?product=<slug>. A router comes with cart and checkout.
const currentSlug = () => new URLSearchParams(window.location.search).get("product");

export default function App() {
  const [slug, setSlug] = useState(currentSlug);

  useEffect(() => {
    const onPop = () => setSlug(currentSlug());
    window.addEventListener("popstate", onPop);
    return () => window.removeEventListener("popstate", onPop);
  }, []);

  const go = (next: string | null) => {
    history.pushState(null, "", next ? `?product=${encodeURIComponent(next)}` : window.location.pathname);
    setSlug(next);
    window.scrollTo(0, 0);
  };

  return (
    <>
      <SkipLink href="#main" />
      <AppBar logo="Storefront" links={[{ label: "Shop", href: "/", active: true }]} />
      <Container as="main" id="main" style={{ paddingBlock: 32 }}>
        {slug ? <ProductPage key={slug} slug={slug} onBack={() => go(null)} /> : <CatalogPage onOpen={go} />}
      </Container>
    </>
  );
}
