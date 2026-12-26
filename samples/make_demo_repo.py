"""Creates a small multi-language demo repository (C#, Kotlin/Android, Python) with five developers so the platform can be tried end-to-end.

Usage:  python samples/make_demo_repo.py            -> samples/repos/demo-shop
Then add employees with e-mails ahmet@, zeynep@, can@, elif@, mert@demo.dev and a repository with
local path /repos/demo-shop (docker) or the absolute path of samples/repos/demo-shop (local run).
"""
import os
import shutil
import stat
import subprocess
import sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "repos", "demo-shop")
AI_TRAILER = "\n\n🤖 Generated with [Claude Code](https://claude.com/claude-code)\n\nCo-Authored-By: Claude <noreply@anthropic.com>"

DEVS = {
    "ahmet": ("Ahmet Yılmaz", "ahmet@demo.dev"),
    "zeynep": ("Zeynep Kaya", "zeynep@demo.dev"),
    "can": ("Can Demir", "can@demo.dev"),
    "elif": ("Elif Şahin", "elif@demo.dev"),
    "mert": ("Mert Aydın", "mert@demo.dev"),
}

FILES = {}

# ---------------- Ahmet: heavy AI use, business logic in controllers, security issues --------------
FILES["ahmet-1"] = {
    "src/Shop.Api/Controllers/OrdersController.cs": '''using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Shop.Api.Controllers;

[ApiController]
[Route("api/orders")]
public class OrdersController : ControllerBase
{
    private readonly ShopDbContext _db;
    private static int _counter;

    public OrdersController(ShopDbContext db)
    {
        _db = db;
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(int id)
    {
        var order = await _db.Orders.FindAsync(id);
        if (order == null) return NotFound();
        return Ok(order);
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateOrderRequest req)
    {
        _counter++;
        if (req == null || req.Items == null || req.Items.Count == 0) return BadRequest();
        var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Id == req.CustomerId);
        if (customer == null) return BadRequest("customer");
        decimal total = 0;
        foreach (var item in req.Items)
        {
            var product = await _db.Products.FirstOrDefaultAsync(p => p.Id == item.ProductId);
            if (product == null) return BadRequest("product");
            if (product.Stock < item.Quantity) return BadRequest("stock");
            if (customer.IsVip && item.Quantity > 10) total += product.Price * item.Quantity * 0.85m;
            else if (customer.IsVip) total += product.Price * item.Quantity * 0.9m;
            else if (item.Quantity > 10) total += product.Price * item.Quantity * 0.95m;
            else total += product.Price * item.Quantity;
            product.Stock -= item.Quantity;
            await _db.SaveChangesAsync();
        }
        var order = new Order { CustomerId = customer.Id, Total = total, CreatedAt = DateTime.UtcNow };
        _db.Orders.Add(order);
        await _db.SaveChangesAsync();
        try
        {
            var mail = new EmailService();
            mail.Send(customer.Email, "Order created", $"Total: {total}");
        }
        catch (Exception)
        {
            var ignored = true;
        }
        return Ok(order);
    }

    [HttpGet("search")]
    public IActionResult Search(string name)
    {
        var list = _db.Orders.FromSqlRaw("SELECT * FROM \\"Orders\\" WHERE \\"Note\\" LIKE '%" + name + "%'").ToList().Where(o => o.Total > 0);
        return Ok(list);
    }
}
''',
    "src/Shop.Api/Services/EmailService.cs": '''using System.Net.Http;

namespace Shop.Api;

public class EmailService
{
    private const string ApiKey = "SG.live-3f9a8b7c6d5e4f3a2b1c";

    public void Send(string to, string subject, string body)
    {
        var client = new HttpClient();
        var result = client.PostAsync("https://mail.example.com/send?key=" + ApiKey, null).Result;
        if (!result.IsSuccessStatusCode)
        {
            throw new Exception("mail failed");
        }
    }

    public async void SendLater(string to)
    {
        await Task.Delay(1000);
        Send(to, "Reminder", "");
    }
}
''',
}
FILES["ahmet-2"] = {
    "src/Shop.Api/Controllers/CustomersController.cs": '''using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace Shop.Api.Controllers;

[ApiController]
[Route("api/customers")]
public class CustomersController : ControllerBase
{
    private readonly ShopDbContext _db;
    public CustomersController(ShopDbContext db) { _db = db; }

    [HttpPost("register")]
    public IActionResult Register(RegisterRequest req)
    {
        var existing = _db.Customers.ToList().FirstOrDefault(c => c.Email == req.Email);
        if (existing != null) return Conflict();
        var hash = Convert.ToHexString(MD5.Create().ComputeHash(Encoding.UTF8.GetBytes(req.Password)));
        var customer = new Customer { Email = req.Email, PasswordHash = hash, IsVip = false };
        _db.Customers.Add(customer);
        _db.SaveChanges();
        return Ok(customer.Id);
    }

    [HttpGet("{id}/report")]
    public IActionResult Report(int id)
    {
        var orders = _db.Orders.Where(o => o.CustomerId == id).ToList();
        string text = "";
        foreach (var o in orders)
        {
            text += $"{o.Id};{o.Total};{o.CreatedAt}\\n";
        }
        return Ok(text);
    }

    [HttpDelete("{id}")]
    public IActionResult Delete(int id)
    {
        try
        {
            var c = _db.Customers.Find(id);
            _db.Customers.Remove(c!);
            _db.SaveChanges();
        }
        catch (Exception ex)
        {
            throw ex;
        }
        return NoContent();
    }
}
''',
}

# ---------------- Zeynep: layered design, tests, some AI use with review ----------------------------
FILES["zeynep-1"] = {
    "src/Shop.Application/Orders/IOrderService.cs": '''namespace Shop.Application.Orders;

public interface IOrderService
{
    Task<OrderDto?> GetAsync(int id, CancellationToken ct);
    Task<OrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken ct);
}
''',
    "src/Shop.Application/Orders/OrderService.cs": '''using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Shop.Application.Orders;

public sealed class OrderService : IOrderService
{
    private readonly IShopDbContext _db;
    private readonly IPricingPolicy _pricing;
    private readonly INotificationSender _notifications;
    private readonly ILogger<OrderService> _logger;

    public OrderService(IShopDbContext db, IPricingPolicy pricing, INotificationSender notifications, ILogger<OrderService> logger)
    {
        _db = db;
        _pricing = pricing;
        _notifications = notifications;
        _logger = logger;
    }

    public async Task<OrderDto?> GetAsync(int id, CancellationToken ct)
    {
        return await _db.Orders.AsNoTracking()
            .Where(o => o.Id == id)
            .Select(o => new OrderDto(o.Id, o.CustomerId, o.Total, o.CreatedAt))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<OrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken ct)
    {
        var customer = await _db.Customers.FindAsync(new object[] { command.CustomerId }, ct);
        if (customer is null) return OrderResult.Fail("Customer not found");

        var productIds = command.Items.Select(i => i.ProductId).ToList();
        var products = await _db.Products.Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);

        var order = new Order { CustomerId = customer.Id, CreatedAt = DateTime.UtcNow };
        foreach (var item in command.Items)
        {
            if (!products.TryGetValue(item.ProductId, out var product)) return OrderResult.Fail($"Product {item.ProductId} not found");
            if (product.Stock < item.Quantity) return OrderResult.Fail($"Insufficient stock for {product.Name}");
            product.Stock -= item.Quantity;
            order.Total += _pricing.LinePrice(customer, product, item.Quantity);
        }

        _db.Orders.Add(order);
        await _db.SaveChangesAsync(ct);
        await SafeNotifyAsync(customer.Email, order, ct);
        return OrderResult.Ok(order.Id);
    }

    private async Task SafeNotifyAsync(string email, Order order, CancellationToken ct)
    {
        try
        {
            await _notifications.SendOrderCreatedAsync(email, order.Id, order.Total, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Notification for order {OrderId} failed", order.Id);
        }
    }
}
''',
    "src/Shop.Application/Orders/PricingPolicy.cs": '''namespace Shop.Application.Orders;

public interface IPricingPolicy
{
    decimal LinePrice(Customer customer, Product product, int quantity);
}

public sealed class PricingPolicy : IPricingPolicy
{
    private const int BulkThreshold = 10;

    public decimal LinePrice(Customer customer, Product product, int quantity)
    {
        var discount = Discount(customer.IsVip, quantity);
        return product.Price * quantity * (1 - discount);
    }

    private static decimal Discount(bool vip, int quantity) => (vip, quantity > BulkThreshold) switch
    {
        (true, true) => 0.15m,
        (true, false) => 0.10m,
        (false, true) => 0.05m,
        _ => 0m
    };
}
''',
}
FILES["zeynep-2"] = {
    "tests/Shop.Tests/PricingPolicyTests.cs": '''using Shop.Application.Orders;
using Xunit;

namespace Shop.Tests;

public class PricingPolicyTests
{
    private readonly PricingPolicy _sut = new();

    [Theory]
    [InlineData(false, 1, 100)]
    [InlineData(false, 20, 1900)]
    [InlineData(true, 1, 90)]
    [InlineData(true, 20, 1700)]
    public void LinePrice_applies_discounts(bool vip, int qty, decimal expected)
    {
        var price = _sut.LinePrice(new Customer { IsVip = vip }, new Product { Price = 100 }, qty);
        Assert.Equal(expected, price);
    }

    [Fact]
    public void LinePrice_is_zero_for_zero_quantity()
    {
        Assert.Equal(0, _sut.LinePrice(new Customer(), new Product { Price = 10 }, 0));
    }
}
''',
    "tests/Shop.Tests/OrderServiceTests.cs": '''using Shop.Application.Orders;
using Xunit;

namespace Shop.Tests;

public class OrderServiceTests
{
    [Fact]
    public async Task PlaceAsync_fails_for_unknown_customer()
    {
        var db = TestDb.Create();
        var sut = new OrderService(db, new PricingPolicy(), new FakeNotifications(), TestLogger.For<OrderService>());
        var result = await sut.PlaceAsync(new PlaceOrderCommand(999, new List<OrderLine>()), CancellationToken.None);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task PlaceAsync_decrements_stock()
    {
        var db = TestDb.Create();
        db.Seed(new Customer { Id = 1 }, new Product { Id = 5, Price = 10, Stock = 3 });
        var sut = new OrderService(db, new PricingPolicy(), new FakeNotifications(), TestLogger.For<OrderService>());
        var result = await sut.PlaceAsync(new PlaceOrderCommand(1, new List<OrderLine> { new(5, 2) }), CancellationToken.None);
        Assert.True(result.Success);
        Assert.Equal(1, db.Products.Single().Stock);
    }
}
''',
}
FILES["zeynep-3"] = {
    "src/Shop.Api/Controllers/V2/OrdersV2Controller.cs": '''using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shop.Application.Orders;

namespace Shop.Api.Controllers.V2;

[ApiController]
[Authorize]
[Route("api/v2/orders")]
public class OrdersV2Controller : ControllerBase
{
    private readonly IOrderService _orders;
    public OrdersV2Controller(IOrderService orders) => _orders = orders;

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        var order = await _orders.GetAsync(id, ct);
        return order is null ? NotFound() : Ok(order);
    }

    [HttpPost]
    public async Task<IActionResult> Place(PlaceOrderCommand command, CancellationToken ct)
    {
        var result = await _orders.PlaceAsync(command, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }
}
''',
}

# ---------------- Can: junior, small contribution --------------------------------------------------------
FILES["can-1"] = {
    "src/Shop.Api/Helpers/stringHelper.cs": '''namespace Shop.Api.Helpers;

public static class stringHelper
{
    public static string slugify(string s)
    {
        return s.ToLower().Replace(" ", "-");
    }
}
''',
}


# ---------------- Hand-written (non-AI) code, so AI vs human quality can be compared -------------------
FILES["ahmet-3"] = {
    "src/Shop.Api/Services/InvoiceService.cs": """using Microsoft.Extensions.Logging;

namespace Shop.Api.Services;

public interface IInvoiceService
{
    Task<Invoice> CreateAsync(int orderId, CancellationToken ct);
}

public sealed class InvoiceService : IInvoiceService
{
    private readonly IOrderRepository _orders;
    private readonly ITaxCalculator _tax;
    private readonly ILogger<InvoiceService> _logger;

    public InvoiceService(IOrderRepository orders, ITaxCalculator tax, ILogger<InvoiceService> logger)
    {
        _orders = orders;
        _tax = tax;
        _logger = logger;
    }

    public async Task<Invoice> CreateAsync(int orderId, CancellationToken ct)
    {
        var order = await _orders.GetAsync(orderId, ct)
            ?? throw new InvalidOperationException($"Order {orderId} not found");

        var net = order.Lines.Sum(l => l.UnitPrice * l.Quantity);
        var tax = _tax.Calculate(net, order.Country);
        var invoice = new Invoice
        {
            OrderId = order.Id,
            Net = net,
            Tax = tax,
            Total = net + tax,
            IssuedAt = DateTime.UtcNow
        };

        _logger.LogInformation("Invoice created for order {OrderId}", orderId);
        return invoice;
    }

    public string Describe(Invoice invoice)
    {
        try
        {
            return $"{invoice.OrderId}: {invoice.Total:0.00}";
        }
        catch (Exception)
        {
            return "";
        }
    }
}
""",
}
FILES["zeynep-4"] = {
    "src/Shop.Application/Customers/CustomerService.cs": """using Microsoft.EntityFrameworkCore;

namespace Shop.Application.Customers;

public interface ICustomerService
{
    Task<IReadOnlyList<CustomerDto>> SearchAsync(string term, int take, CancellationToken ct);
    Task<bool> PromoteToVipAsync(int customerId, CancellationToken ct);
}

public sealed class CustomerService : ICustomerService
{
    private const decimal VipThreshold = 10_000m;
    private readonly IShopDbContext _db;

    public CustomerService(IShopDbContext db) => _db = db;

    public async Task<IReadOnlyList<CustomerDto>> SearchAsync(string term, int take, CancellationToken ct)
    {
        return await _db.Customers.AsNoTracking()
            .Where(c => EF.Functions.ILike(c.Email, $"%{term}%"))
            .OrderBy(c => c.Email)
            .Take(Math.Clamp(take, 1, 100))
            .Select(c => new CustomerDto(c.Id, c.Email, c.IsVip))
            .ToListAsync(ct);
    }

    public async Task<bool> PromoteToVipAsync(int customerId, CancellationToken ct)
    {
        var customer = await _db.Customers.FindAsync(new object[] { customerId }, ct);
        if (customer is null || customer.IsVip) return false;

        var spent = await _db.Orders.Where(o => o.CustomerId == customerId).SumAsync(o => o.Total, ct);
        if (spent < VipThreshold) return false;

        customer.IsVip = true;
        await _db.SaveChangesAsync(ct);
        return true;
    }
}
""",
}


# ---------------- Elif: Android (Kotlin), clean architecture, tests, one or two slips --------------------
FILES["elif-1"] = {
    "mobile/app/src/main/java/com/demoshop/app/data/ProductRepository.kt": """package com.demoshop.app.data

import javax.inject.Inject
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

data class Product(val id: Long, val name: String, val price: Double, val stock: Int)

interface ProductApi {
    suspend fun products(page: Int): List<Product>
    suspend fun product(id: Long): Product
}

interface ProductDao {
    suspend fun upsertAll(items: List<Product>)
    suspend fun all(): List<Product>
}

sealed interface LoadResult<out T> {
    data class Success<T>(val value: T) : LoadResult<T>
    data class Failure(val message: String) : LoadResult<Nothing>
}

class ProductRepository @Inject constructor(
    private val api: ProductApi,
    private val dao: ProductDao,
) {
    suspend fun refresh(page: Int): LoadResult<List<Product>> = withContext(Dispatchers.IO) {
        try {
            val items = api.products(page)
            dao.upsertAll(items)
            LoadResult.Success(items)
        } catch (e: java.io.IOException) {
            LoadResult.Failure(e.message ?: "Ağ hatası")
        }
    }

    suspend fun cached(): List<Product> = dao.all()

    suspend fun detail(id: Long): LoadResult<Product> =
        try {
            LoadResult.Success(api.product(id))
        } catch (e: java.io.IOException) {
            LoadResult.Failure(e.message ?: "Ağ hatası")
        }
}
""",
    "mobile/app/src/main/java/com/demoshop/app/ui/ProductListViewModel.kt": """package com.demoshop.app.ui

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.demoshop.app.data.LoadResult
import com.demoshop.app.data.Product
import com.demoshop.app.data.ProductRepository
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch

data class ProductListState(
    val loading: Boolean = false,
    val items: List<Product> = emptyList(),
    val error: String? = null,
)

@HiltViewModel
class ProductListViewModel @Inject constructor(
    private val repository: ProductRepository,
) : ViewModel() {
    private val _state = MutableStateFlow(ProductListState())
    val state: StateFlow<ProductListState> = _state

    private var selected: Product? = null

    fun load(page: Int = 1) {
        _state.value = _state.value.copy(loading = true, error = null)
        viewModelScope.launch {
            when (val result = repository.refresh(page)) {
                is LoadResult.Success -> _state.value = ProductListState(items = result.value)
                is LoadResult.Failure -> _state.value = ProductListState(items = repository.cached(), error = result.message)
            }
        }
    }

    fun select(product: Product) {
        selected = product
    }

    fun selectedName(): String = selected!!.name

    fun inStock(): List<Product> = _state.value.items.filter { it.stock > 0 }
}
""",
    "mobile/app/src/main/java/com/demoshop/app/ui/ProductListActivity.kt": """package com.demoshop.app.ui

import android.os.Bundle
import androidx.activity.viewModels
import androidx.appcompat.app.AppCompatActivity
import androidx.lifecycle.lifecycleScope
import dagger.hilt.android.AndroidEntryPoint
import kotlinx.coroutines.GlobalScope
import kotlinx.coroutines.launch

@AndroidEntryPoint
class ProductListActivity : AppCompatActivity() {
    private val viewModel: ProductListViewModel by viewModels()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        lifecycleScope.launch {
            viewModel.state.collect { render(it) }
        }
        GlobalScope.launch {
            Analytics.track("product_list_opened")
        }
        viewModel.load()
    }

    private fun render(state: ProductListState) {
        title = if (state.loading) "Yükleniyor…" else "Ürünler (${state.items.size})"
        state.error?.let { showError(it) }
    }

    private fun showError(message: String) {
        Snackbar.show(this, message)
    }
}
""",
}

FILES["elif-2"] = {
    "mobile/app/src/test/java/com/demoshop/app/ProductListViewModelTest.kt": """package com.demoshop.app

import com.demoshop.app.data.LoadResult
import com.demoshop.app.data.Product
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import org.junit.Test

class ProductListViewModelTest {
    private val items = listOf(Product(1, "Kalem", 10.0, 3), Product(2, "Defter", 25.0, 0))

    @Test
    fun `in stock filter hides empty products`() {
        val vm = FakeViewModels.withItems(items)
        assertEquals(listOf("Kalem"), vm.inStock().map { it.name })
    }

    @Test
    fun `failure falls back to cached items`() {
        val vm = FakeViewModels.failing(cached = items)
        vm.load()
        assertEquals(2, vm.state.value.items.size)
        assertTrue(vm.state.value.error != null)
    }

    @Test
    fun `success result carries items`() {
        val result: LoadResult<List<Product>> = LoadResult.Success(items)
        assertTrue(result is LoadResult.Success)
    }
}
""",
}

# ---------------- Mert: Python FastAPI service, mostly AI generated, several security issues ------------
FILES["mert-1"] = {
    "services/pricing-api/app/main.py": """import sqlite3
import requests
from fastapi import FastAPI, HTTPException

app = FastAPI(title="pricing-api")
PAYMENT_API_KEY = "pk_live_9f8e7d6c5b4a39281706"
DB_PATH = "pricing.db"


def get_db():
    return sqlite3.connect(DB_PATH)


@app.get("/products/{name}")
async def find_product(name: str):
    db = get_db()
    rows = db.execute(f"SELECT * FROM products WHERE name = '{name}'").fetchall()
    if not rows:
        raise HTTPException(status_code=404, detail="not found")
    return {"items": rows}


@app.post("/orders/price")
async def price_order(items: list, coupon: str = None, tags=[]):
    db = get_db()
    total = 0
    for item in items:
        product = db.execute("SELECT price, stock FROM products WHERE id = ?", (item["id"],)).fetchone()
        if product is None:
            continue
        if product[1] < item["qty"]:
            raise HTTPException(status_code=409, detail="stock")
        total += product[0] * item["qty"]
    if coupon:
        resp = requests.get("https://coupons.example.org/check/" + coupon, timeout=5)
        if resp.status_code == 200:
            total = total * (1 - resp.json()["rate"])
    tags.append("priced")
    return {"total": round(total, 2), "tags": tags}


@app.post("/payments")
async def pay(order_id: int, amount: float):
    try:
        resp = requests.post("https://pay.example.org/charge",
                             json={"order": order_id, "amount": amount, "key": PAYMENT_API_KEY}, timeout=10)
        return resp.json()
    except:
        pass
    return {"status": "failed"}


@app.get("/report")
async def report(day: str):
    db = get_db()
    lines = ""
    for row in db.execute("SELECT id, total FROM orders WHERE day = '%s'" % day):
        lines += f"{row[0]};{row[1]}\\n"
    return {"csv": lines}
""",
}

FILES["mert-2"] = {
    "services/pricing-api/app/discounts.py": """from dataclasses import dataclass


@dataclass
class Discount:
    code: str
    rate: float
    min_total: float = 0.0


DISCOUNTS = [Discount("WELCOME", 0.1), Discount("BIG", 0.15, 500.0)]


def applicable(total: float, code: str) -> Discount | None:
    for d in DISCOUNTS:
        if d.code == code and total >= d.min_total:
            return d
    return None


def apply(total: float, code: str) -> float:
    d = applicable(total, code)
    return round(total * (1 - d.rate), 2) if d else total


def vip_rate(order_count: int, lifetime_total: float) -> float:
    if order_count > 50 or lifetime_total > 10000:
        return 0.2
    if order_count > 20:
        return 0.1
    return 0.0


def describe(d: Discount) -> str:
    return f"{d.code}: %{int(d.rate * 100)}"


def best(total: float, codes: list[str]) -> Discount | None:
    options = [d for d in (applicable(total, c) for c in codes) if d]
    return max(options, key=lambda d: d.rate, default=None)


def summary(total: float, codes: list[str]) -> dict:
    chosen = best(total, codes)
    return {
        "total": total,
        "discount": describe(chosen) if chosen else None,
        "final": apply(total, chosen.code) if chosen else total,
    }
""",
}

# Mert fixes the AI-generated report endpoint a few days later: short-term churn of AI code.
_MAIN = "services/pricing-api/app/main.py"
FILES["mert-3"] = {
    _MAIN: FILES["mert-1"][_MAIN].replace(
        """    lines = ""
    for row in db.execute("SELECT id, total FROM orders WHERE day = '%s'" % day):
        lines += f"{row[0]};{row[1]}\\n"
    return {"csv": lines}""",
        """    rows = db.execute("SELECT id, total FROM orders WHERE day = ?", (day,)).fetchall()
    return {"csv": "\\n".join(f"{r[0]};{r[1]}" for r in rows)}"""),
}
assert FILES["mert-3"][_MAIN] != FILES["mert-1"][_MAIN]

COMMITS = [
    ("ahmet", "ahmet-1", "Add orders endpoint and email service" + AI_TRAILER),
    ("zeynep", "zeynep-1", "Introduce application layer for orders" + AI_TRAILER),
    ("zeynep", "zeynep-2", "Add unit tests for pricing and order service"),
    ("ahmet", "ahmet-2", "Add customer registration and reports" + AI_TRAILER),
    ("can", "can-1", "add slug helper"),
    ("zeynep", "zeynep-3", "Add v2 orders controller using IOrderService" + AI_TRAILER),
    ("ahmet", "ahmet-3", "Add invoice service"),
    ("zeynep", "zeynep-4", "Add customer search and VIP promotion"),
    ("elif", "elif-1", "Android: product list with ViewModel and repository"),
    ("mert", "mert-1", "Pricing API with FastAPI" + AI_TRAILER),
    ("elif", "elif-2", "Android: unit tests for product list"),
    ("mert", "mert-2", "Discount helpers" + AI_TRAILER),
    ("mert", "mert-3", "Fix SQL injection in report endpoint"),
]


def _force_remove(func, path, _exc):
    # Windows: git object files are read-only, clear the flag and retry
    os.chmod(path, stat.S_IWRITE)
    func(path)


def remove_tree(path):
    if sys.version_info >= (3, 12):
        shutil.rmtree(path, onexc=_force_remove)
    else:
        shutil.rmtree(path, onerror=_force_remove)


def git(*args, env=None):
    subprocess.run(["git", "-C", ROOT, *args], check=True, capture_output=True, env=env)


def main():
    if os.path.exists(ROOT):
        remove_tree(ROOT)
    os.makedirs(ROOT)
    git("init", "-q", "-b", "main")
    # Fixed timestamps -> identical commit SHAs on every run, so re-running the demo does not create "new" history.
    def stamp(i):
        return f"2026-09-{1 + i:02d}T10:{(i * 7) % 60:02d}:00+03:00"
    for i, (dev, key, message) in enumerate(COMMITS):
        name, email = DEVS[dev]
        for path, content in FILES[key].items():
            full = os.path.join(ROOT, path)
            os.makedirs(os.path.dirname(full), exist_ok=True)
            with open(full, "w", encoding="utf-8", newline="\n") as fh:
                fh.write(content)
            git("add", path)
        env = {**os.environ, "GIT_AUTHOR_NAME": name, "GIT_AUTHOR_EMAIL": email,
               "GIT_COMMITTER_NAME": name, "GIT_COMMITTER_EMAIL": email,
               "GIT_AUTHOR_DATE": stamp(i), "GIT_COMMITTER_DATE": stamp(i)}
        git("commit", "-q", "-m", message, env=env)
    # Zeynep reviews the AI-generated service afterwards (human follow-up on AI code)
    svc = os.path.join(ROOT, "src/Shop.Application/Orders/OrderService.cs")
    with open(svc, "a", encoding="utf-8", newline="\n") as fh:
        fh.write("\n// Reviewed: transaction boundaries verified manually.\n")
    git("add", ".")
    name, email = DEVS["zeynep"]
    git("commit", "-q", "-m", "Review order service", env={**os.environ, "GIT_AUTHOR_NAME": name, "GIT_AUTHOR_EMAIL": email,
                                                         "GIT_COMMITTER_NAME": name, "GIT_COMMITTER_EMAIL": email,
                                                         "GIT_AUTHOR_DATE": stamp(len(COMMITS)), "GIT_COMMITTER_DATE": stamp(len(COMMITS))})
    print(f"Demo repository created at {ROOT}")


if __name__ == "__main__":
    sys.exit(main())
