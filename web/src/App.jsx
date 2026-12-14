import { useMemo, useState } from "react";
import {
  Archive,
  ArrowDownRight,
  ArrowUpRight,
  BarChart3,
  Bell,
  BookOpen,
  Check,
  ChevronRight,
  CircleUserRound,
  Clock3,
  LayoutGrid,
  Minus,
  Package,
  Plus,
  ReceiptText,
  RotateCcw,
  Search,
  Settings,
  ShoppingBag,
  Trash2,
  TrendingUp,
  TriangleAlert,
  X,
} from "lucide-react";

const products = [
  { id: 1, name: "New International Version Bible", category: "Books", barcode: "JB-BOOK-001", price: 1250, stock: 12, reorder: 3 },
  { id: 2, name: "King James Version Bible", category: "Books", barcode: "JB-BOOK-002", price: 1100, stock: 10, reorder: 3 },
  { id: 3, name: "Good News Bible", category: "Books", barcode: "JB-BOOK-003", price: 850, stock: 8, reorder: 2 },
  { id: 4, name: "Daily Devotional", category: "Books", barcode: "JB-BOOK-005", price: 600, stock: 7, reorder: 2 },
  { id: 5, name: "Large Print Bible", category: "Books", barcode: "JB-BOOK-011", price: 1450, stock: 3, reorder: 3 },
  { id: 6, name: "A4 Exercise Book 96 Pages", category: "Stationery", barcode: "JB-STAT-001", price: 50, stock: 80, reorder: 20 },
  { id: 7, name: "A5 Exercise Book 48 Pages", category: "Stationery", barcode: "JB-STAT-002", price: 30, stock: 100, reorder: 25 },
  { id: 8, name: "Blue Ballpoint Pen", category: "Stationery", barcode: "JB-STAT-003", price: 15, stock: 120, reorder: 30 },
  { id: 9, name: "Coloured Pencil Set 12", category: "Stationery", barcode: "JB-STAT-008", price: 180, stock: 8, reorder: 3 },
  { id: 10, name: "A4 Copy Paper Ream 80gsm", category: "Paper", barcode: "JB-PAPER-001", price: 650, stock: 25, reorder: 8 },
  { id: 11, name: "A3 Copy Paper Ream 80gsm", category: "Paper", barcode: "JB-PAPER-003", price: 1150, stock: 2, reorder: 2 },
  { id: 12, name: "Photocopy A4 Black and White", category: "Services", barcode: "JB-SERVICE-001", price: 5, stock: null, reorder: null },
];

const navigation = [
  { id: "checkout", label: "Checkout", icon: ShoppingBag },
  { id: "products", label: "Products", icon: Package },
  { id: "stock", label: "Stock control", icon: Archive, badge: "2" },
  { id: "reports", label: "Daily report", icon: BarChart3 },
];

const money = (value) => `KES ${Math.max(0, value).toLocaleString("en-KE")}`;

function App() {
  const [view, setView] = useState("checkout");
  const [query, setQuery] = useState("");
  const [cart, setCart] = useState([
    { ...products[5], quantity: 2 },
    { ...products[7], quantity: 3 },
  ]);
  const [cash, setCash] = useState("");
  const [notice, setNotice] = useState("");

  const filteredProducts = useMemo(() => {
    const term = query.trim().toLowerCase();
    if (!term) return products;
    return products.filter((product) =>
      `${product.name} ${product.category} ${product.barcode}`.toLowerCase().includes(term),
    );
  }, [query]);

  const subtotal = cart.reduce((sum, item) => sum + item.price * item.quantity, 0);
  const cashValue = Number(cash) || 0;

  const addToCart = (product) => {
    setCart((current) => {
      const existing = current.find((item) => item.id === product.id);
      return existing
        ? current.map((item) =>
            item.id === product.id ? { ...item, quantity: item.quantity + 1 } : item,
          )
        : [...current, { ...product, quantity: 1 }];
    });
  };

  const updateQuantity = (id, delta) => {
    setCart((current) =>
      current
        .map((item) => (item.id === id ? { ...item, quantity: item.quantity + delta } : item))
        .filter((item) => item.quantity > 0),
    );
  };

  const completeSale = () => {
    if (!cart.length || cashValue < subtotal) return;
    setNotice(`Sale complete · ${money(cashValue - subtotal)} change due`);
    setCart([]);
    setCash("");
    window.setTimeout(() => setNotice(""), 4200);
  };

  const viewTitles = {
    checkout: ["New sale", "Tuesday, 11 December · Till 01"],
    products: ["Product catalogue", `${products.length} products in this prototype`],
    stock: ["Stock control", "Review stock levels and recent movement"],
    reports: ["Daily report", "Today · Tuesday, 11 December"],
  };

  return (
    <div className="app-shell">
      <aside className="sidebar">
        <div className="brand">
          <div className="brand-mark"><BookOpen size={23} strokeWidth={2.2} /></div>
          <div>
            <strong>JAMII</strong>
            <span>BOOKSELLERS</span>
          </div>
        </div>

        <nav aria-label="Primary navigation">
          <p className="nav-kicker">Workspace</p>
          {navigation.map(({ id, label, icon: Icon, badge }) => (
            <button
              className={`nav-item ${view === id ? "active" : ""}`}
              key={id}
              onClick={() => setView(id)}
            >
              <Icon size={19} />
              <span>{label}</span>
              {badge && <b>{badge}</b>}
            </button>
          ))}
          <p className="nav-kicker nav-kicker-spaced">Tools</p>
          <button className="nav-item" onClick={() => setNotice("Receipt lookup opened")}>
            <ReceiptText size={19} /><span>Receipts</span>
          </button>
          <button className="nav-item" onClick={() => setNotice("Settings opened")}>
            <Settings size={19} /><span>Settings</span>
          </button>
        </nav>

        <div className="sidebar-footer">
          <span className="status-dot" />
          <div><strong>Offline ready</strong><small>All changes saved locally</small></div>
        </div>
      </aside>

      <main>
        <header className="topbar">
          <div>
            <h1>{viewTitles[view][0]}</h1>
            <p>{viewTitles[view][1]}</p>
          </div>
          <div className="topbar-actions">
            <button className="icon-button" aria-label="Notifications"><Bell size={19} /></button>
            <div className="user-chip">
              <CircleUserRound size={24} />
              <div><strong>Grace Mwikali</strong><span>Manager</span></div>
              <ChevronRight size={16} />
            </div>
          </div>
        </header>

        <div className="content">
          {view === "checkout" && (
            <Checkout
              query={query}
              setQuery={setQuery}
              products={filteredProducts}
              cart={cart}
              addToCart={addToCart}
              updateQuantity={updateQuantity}
              removeFromCart={(id) => setCart((items) => items.filter((item) => item.id !== id))}
              subtotal={subtotal}
              cash={cash}
              setCash={setCash}
              completeSale={completeSale}
            />
          )}
          {view === "products" && <Products query={query} setQuery={setQuery} products={filteredProducts} />}
          {view === "stock" && <Stock />}
          {view === "reports" && <Reports />}
        </div>
      </main>

      {notice && (
        <div className="toast" role="status">
          <span><Check size={17} /></span>{notice}
          <button onClick={() => setNotice("")} aria-label="Dismiss"><X size={16} /></button>
        </div>
      )}
    </div>
  );
}

function Checkout({ query, setQuery, products: results, cart, addToCart, updateQuantity, removeFromCart, subtotal, cash, setCash, completeSale }) {
  const change = Math.max(0, (Number(cash) || 0) - subtotal);
  const canComplete = cart.length > 0 && Number(cash) >= subtotal;

  return (
    <div className="checkout-grid">
      <section className="panel product-browser">
        <div className="search-box">
          <Search size={20} />
          <input
            autoFocus
            value={query}
            onChange={(event) => setQuery(event.target.value)}
            placeholder="Search product, barcode or ISBN"
            aria-label="Search products"
          />
          <kbd>F2</kbd>
        </div>
        <div className="section-heading">
          <div><h2>Products</h2><p>{results.length} results available</p></div>
          <button className="filter-button"><LayoutGrid size={17} /> All items</button>
        </div>
        <div className="product-list">
          {results.map((product) => (
            <button className="product-row" key={product.id} onClick={() => addToCart(product)}>
              <span className={`product-icon ${product.category.toLowerCase()}`}>
                {product.category === "Books" ? <BookOpen size={20} /> : <Package size={20} />}
              </span>
              <span className="product-info">
                <strong>{product.name}</strong>
                <small>{product.barcode} · {product.category}</small>
              </span>
              <span className="stock-copy">
                <small>{product.stock === null ? "Service" : `${product.stock} in stock`}</small>
                <strong>{money(product.price)}</strong>
              </span>
              <span className="add-circle"><Plus size={18} /></span>
            </button>
          ))}
        </div>
      </section>

      <section className="panel cart-panel">
        <div className="cart-title">
          <div><h2>Current sale</h2><p>{cart.reduce((sum, item) => sum + item.quantity, 0)} items</p></div>
          <button className="text-button" onClick={() => cart.forEach((item) => removeFromCart(item.id))}>Clear</button>
        </div>
        <div className="cart-lines">
          {cart.length ? cart.map((item) => (
            <div className="cart-line" key={item.id}>
              <div className="cart-line-top">
                <div><strong>{item.name}</strong><small>{money(item.price)} each</small></div>
                <button className="remove-button" onClick={() => removeFromCart(item.id)} aria-label={`Remove ${item.name}`}><Trash2 size={16} /></button>
              </div>
              <div className="cart-line-bottom">
                <div className="stepper">
                  <button onClick={() => updateQuantity(item.id, -1)}><Minus size={15} /></button>
                  <span>{item.quantity}</span>
                  <button onClick={() => updateQuantity(item.id, 1)}><Plus size={15} /></button>
                </div>
                <strong>{money(item.price * item.quantity)}</strong>
              </div>
            </div>
          )) : (
            <div className="empty-cart"><ShoppingBag size={30} /><strong>Your sale is empty</strong><p>Select an item to get started.</p></div>
          )}
        </div>
        <div className="payment">
          <div className="total-row muted"><span>Subtotal</span><span>{money(subtotal)}</span></div>
          <div className="total-row muted"><span>Discount</span><button>Add discount</button></div>
          <div className="grand-total"><span>Total</span><strong>{money(subtotal)}</strong></div>
          <label htmlFor="cash">Cash received</label>
          <div className="cash-input">
            <span>KES</span>
            <input id="cash" inputMode="numeric" value={cash} onChange={(event) => setCash(event.target.value.replace(/\D/g, ""))} placeholder="0" />
          </div>
          <div className="change-row"><span>Change due</span><strong>{money(change)}</strong></div>
          <button className="complete-button" disabled={!canComplete} onClick={completeSale}>
            Complete cash sale <span>{money(subtotal)}</span>
          </button>
        </div>
      </section>
    </div>
  );
}

function Products({ query, setQuery, products: rows }) {
  return (
    <section className="panel table-panel">
      <div className="table-toolbar">
        <div className="search-box compact"><Search size={18} /><input value={query} onChange={(event) => setQuery(event.target.value)} placeholder="Search catalogue" /></div>
        <button className="primary-button"><Plus size={18} /> Add product</button>
      </div>
      <div className="data-table">
        <div className="data-row data-header"><span>Product</span><span>Category</span><span>Barcode / ISBN</span><span>Stock</span><span>Price</span></div>
        {rows.map((product) => (
          <div className="data-row" key={product.id}>
            <span><strong>{product.name}</strong><small>Jamii Wholesale</small></span>
            <span><em>{product.category}</em></span>
            <span>{product.barcode}</span>
            <span>{product.stock ?? "Not tracked"}</span>
            <span><strong>{money(product.price)}</strong></span>
          </div>
        ))}
      </div>
    </section>
  );
}

function Stock() {
  const lowStock = products.filter((product) => product.stock !== null && product.stock <= product.reorder);
  return (
    <>
      <div className="stats-grid">
        <Stat icon={Package} label="Tracked products" value="25" note="Across 3 categories" />
        <Stat icon={TriangleAlert} label="Low stock" value="2" note="Needs attention" danger />
        <Stat icon={ArrowDownRight} label="Units received" value="84" note="This week" />
        <Stat icon={ArrowUpRight} label="Units sold" value="129" note="This week" />
      </div>
      <section className="panel table-panel">
        <div className="table-title"><div><h2>Low-stock items</h2><p>Products at or below their reorder level</p></div><button className="secondary-button"><RotateCcw size={17} /> Refresh</button></div>
        <div className="data-table stock-table">
          <div className="data-row data-header"><span>Product</span><span>On hand</span><span>Reorder at</span><span>Supplier</span><span>Status</span></div>
          {lowStock.map((product) => (
            <div className="data-row" key={product.id}>
              <span><strong>{product.name}</strong><small>{product.barcode}</small></span>
              <span><strong>{product.stock}</strong></span>
              <span>{product.reorder}</span>
              <span>Jamii Wholesale</span>
              <span><em className="status-pill">Reorder</em></span>
            </div>
          ))}
        </div>
      </section>
    </>
  );
}

function Reports() {
  return (
    <>
      <div className="stats-grid">
        <Stat icon={TrendingUp} label="Net sales" value="KES 24,850" note="12.4% from yesterday" positive />
        <Stat icon={ReceiptText} label="Transactions" value="43" note="KES 578 average" />
        <Stat icon={ShoppingBag} label="Items sold" value="87" note="2.0 items per sale" />
        <Stat icon={Clock3} label="Last sale" value="4:42 PM" note="Receipt #0043" />
      </div>
      <div className="report-grid">
        <section className="panel report-card">
          <div className="table-title"><div><h2>Sales by category</h2><p>Today’s net sales</p></div><button className="filter-button">Today</button></div>
          {[
            ["Books", 14250, 57],
            ["Stationery", 6800, 27],
            ["Paper", 2900, 12],
            ["Services", 900, 4],
          ].map(([name, total, percent]) => (
            <div className="bar-row" key={name}>
              <div><span>{name}</span><strong>{money(total)}</strong></div>
              <div className="bar-track"><span style={{ width: `${percent}%` }} /></div>
            </div>
          ))}
        </section>
        <section className="panel cash-close">
          <span className="eyebrow">End of day</span>
          <h2>Cash close</h2>
          <p>Count your drawer and record the final balance when trading is complete.</p>
          <div><span>Opening float</span><strong>KES 5,000</strong></div>
          <div><span>Cash sales</span><strong>KES 24,850</strong></div>
          <div className="expected"><span>Expected in drawer</span><strong>KES 29,850</strong></div>
          <button className="primary-button">Start cash close <ChevronRight size={17} /></button>
        </section>
      </div>
    </>
  );
}

function Stat({ icon: Icon, label, value, note, danger, positive }) {
  return (
    <section className="panel stat-card">
      <span className={`stat-icon ${danger ? "danger" : ""}`}><Icon size={20} /></span>
      <div><p>{label}</p><strong>{value}</strong><small className={positive ? "positive" : ""}>{note}</small></div>
    </section>
  );
}

export default App;
