using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using productStore.Api.Data;
using productStore.Api.Models;
using ProductStore.Api.Models;
using ProductStore.Api.Services;

namespace ProductStore.Api.Endpoints;

public class CheckoutItem
{
    public Guid ProductId { get; set; }
    public int Quantity { get; set; } = 1;
}

public class CheckoutRequest
{
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public bool SmsUpdates { get; set; } = true;
    public string DeliveryAddress { get; set; } = "";
    public decimal DepositAmount { get; set; }
    public string PaymentMethod { get; set; } = "";
    public Guid? CountryId { get; set; }
    public Guid? PaymentMethodId { get; set; }
    public List<CheckoutItem> Items { get; set; } = new();
}

public class PaymentNotice
{
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string TransactionId { get; set; } = "";
}

public static class CheckoutEndpoints
{
    private static readonly string[] Methods = { "MVola" };
    private const int MaxQuantity = 10;
    private const int MaxLines = 20;

    public static void MapCheckoutEndpoints(this WebApplication app)
    {
        app.MapPost("/checkout", async (
            CheckoutRequest req,
            ProductStoreContext db,
            IConfiguration config,
            EmailNotificationQueue emailQueue,
            OrderNotifications notifications,
            AdminChangeNotifier realtime,
            CancellationToken cancellationToken) =>
        {
            var name = (req.FullName ?? "").Trim();
            var phone = PhoneNumber.Normalize(req.Phone);
            if (!EmailAddress.TryNormalize(req.Email, out var emailAddress))
                return Results.BadRequest("That email address does not look right. You can leave it empty.");

            if (name.Length == 0 || string.IsNullOrWhiteSpace(req.DeliveryAddress))
                return Results.BadRequest("Name and a delivery address are required.");
            if (phone is null)
                return Results.BadRequest("Enter a valid phone number, for example +269 321 2345 or 321 2345.");
            if (!Methods.Contains(req.PaymentMethod) && req.PaymentMethodId is null)
                return Results.BadRequest("Choose how you will pay the deposit.");
            if (req.Items.Count == 0 || req.Items.Count > MaxLines)
                return Results.BadRequest("Your cart is empty.");
            if (req.Items.Any(i => i.Quantity < 1 || i.Quantity > MaxQuantity))
                return Results.BadRequest($"Each quantity must be between 1 and {MaxQuantity}.");

            var wanted = req.Items
                .GroupBy(i => i.ProductId)
                .Select(g => new { ProductId = g.Key, Quantity = Math.Min(MaxQuantity, g.Sum(i => i.Quantity)) })
                .ToList();
            var ids = wanted.Select(w => w.ProductId).ToList();
            var products = await db.Products.Where(p => ids.Contains(p.Id)).ToListAsync(cancellationToken);
            if (products.Count != ids.Count)
                return Results.BadRequest("One of the products in your cart is no longer available.");

            var lines = wanted
                .Select(w => (Item: products.First(p => p.Id == w.ProductId), Qty: w.Quantity))
                .ToList();
            var total = lines.Sum(l => l.Item.Price * l.Qty);
            var minDeposit = Math.Ceiling(total * 0.40m);
            var deposit = Math.Round(req.DepositAmount, 0, MidpointRounding.AwayFromZero);
            if (deposit < minDeposit)
                return Results.BadRequest($"The deposit must be at least {minDeposit:0} KMF, which is 40% of the total.");
            if (deposit > total)
                return Results.BadRequest("The deposit cannot be more than the total.");

            Country? country = null;
            PaymentMethod? method = null;
            if (req.PaymentMethodId is Guid methodId)
            {
                method = await db.PaymentMethods
                    .Include(m => m.Country)
                    .FirstOrDefaultAsync(m => m.Id == methodId, cancellationToken);
                if (method is null || !method.Enabled)
                    return Results.BadRequest("That payment method is no longer offered. Pick another one.");
                if (method.Country is null || !method.Country.Enabled)
                    return Results.BadRequest("That payment method belongs to a country that is switched off.");
                country = method.Country;
            }
            else if (req.CountryId is Guid selectedCountry)
            {
                country = await db.Countries.FirstOrDefaultAsync(c => c.Id == selectedCountry, cancellationToken);
                if (country is null || !country.Enabled)
                    return Results.BadRequest("Pick the country you are ordering from.");
            }
            if (req.CountryId is Guid wantedCountry && country is not null && wantedCountry != country.Id)
                return Results.BadRequest("That payment method cannot be used in the country you selected.");

            var methodName = (method?.Name ?? req.PaymentMethod).Trim();
            if (methodName.Length == 0)
                return Results.BadRequest("Choose how you will pay the deposit.");

            var normalizedName = name.ToLowerInvariant();
            var customer = emailAddress.Length > 0
                ? await db.Customers.FirstOrDefaultAsync(c =>
                    c.Email.ToLower() == emailAddress && c.FullName.ToLower() == normalizedName, cancellationToken)
                : null;
            customer ??= await db.Customers.FirstOrDefaultAsync(c =>
                c.Phone == phone && c.FullName.ToLower() == normalizedName, cancellationToken);

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (customer is null)
            {
                customer = new Customer
                {
                    FullName = name,
                    Email = emailAddress,
                    Phone = phone,
                    SmsUpdates = req.SmsUpdates,
                    Address = req.DeliveryAddress.Trim()
                };
                db.Customers.Add(customer);
                await db.SaveChangesAsync(cancellationToken);
            }
            else
            {
                if (emailAddress.Length > 0 && !string.Equals(customer.Email, emailAddress, StringComparison.OrdinalIgnoreCase))
                    customer.Email = emailAddress;
                customer.FullName = name;
                customer.Phone = phone;
                customer.Address = req.DeliveryAddress.Trim();
                customer.SmsUpdates = req.SmsUpdates;
                await db.SaveChangesAsync(cancellationToken);
            }

            var first = lines[0].Item;
            var summary = string.Join(", ", lines.Select(l => l.Qty > 1 ? $"{l.Item.Model} x{l.Qty}" : l.Item.Model));
            var order = new Command
            {
                ReferenceNumber = OrderTracking.NewReferenceNumber(),
                CustomerId = customer.Id,
                ProductId = first.Id,
                Quantity = lines.Sum(l => l.Qty),
                Model = summary,
                ImageUrl = first.ImageUrl,
                GenreId = first.GenreId,
                ColorId = first.ColorId,
                SizeId = first.SizeId,
                DeliveryAddress = req.DeliveryAddress.Trim(),
                Date = DateOnly.FromDateTime(DateTime.UtcNow),
                Status = "Pending",
                Total = total,
                DepositAmount = deposit,
                PaymentStatus = "Unpaid",
                PaymentMethod = methodName,
                CountryId = country?.Id,
                CountryName = country?.Name,
                Currency = country?.Currency,
                TotalInCurrency = country is null ? null : CurrencyConverter.ToCurrency(total, country)
            };
            db.Commands.Add(order);
            await db.SaveChangesAsync(cancellationToken);

            db.CommandItems.AddRange(lines.Select(l => new CommandItem
            {
                CommandId = order.Id,
                ProductId = l.Item.Id,
                Model = l.Item.Model,
                UnitPrice = l.Item.Price,
                Quantity = l.Qty
            }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            string instructions;
            string? account;
            if (method is not null)
            {
                // A method the owner described himself must not fall back to the MVola wording.
                instructions = PaymentSettings.Render(method.Instructions, method.Number);
                account = string.IsNullOrWhiteSpace(method.Number) ? null : method.Number.Trim();
            }
            else
            {
                var payment = await PaymentSettings.ResolveMVolaAsync(db, config, cancellationToken);
                instructions = payment.Instructions;
                account = payment.MVolaNumber;
            }
            var notificationResult = notifications.QueueOrderCreated(order, customer, instructions);

            await realtime.NotifyAsync(["commands", "customers", "commissions"], cancellationToken);

            return Results.Ok(new
            {
                reference = order.ReferenceNumber,
                items = lines.Select(l => new { model = l.Item.Model, quantity = l.Qty, lineTotal = l.Item.Price * l.Qty }),
                total,
                deposit,
                balance = total - deposit,
                method = methodName,
                instructions,
                mvolaNumber = account,
                country = order.CountryName,
                currency = order.Currency,
                symbol = country?.Symbol,
                decimals = country?.Decimals ?? 0,
                totalInCurrency = order.TotalInCurrency,
                depositInCurrency = country is null ? (decimal?)null : CurrencyConverter.ToCurrency(deposit, country),
                balanceInCurrency = country is null ? (decimal?)null : CurrencyConverter.ToCurrency(total - deposit, country),
                emailQueued = notificationResult.EmailQueued,
                smsQueued = notificationResult.SmsQueued,
                smsRequested = customer.SmsUpdates,
                phone
            });
        }).RequireRateLimiting("checkout");

        app.MapPost("/checkout/{reference}/payment", async (
            string reference,
            PaymentNotice notice,
            ProductStoreContext db,
            IConfiguration config,
            EmailNotificationQueue emailQueue,
            OrderNotifications notifications,
            AdminChangeNotifier realtime,
            CancellationToken cancellationToken) =>
        {
            var transactionId = (notice.TransactionId ?? "").Trim();
            if (transactionId.Length is < 3 or > 100)
                return Results.BadRequest("Enter a transaction ID between 3 and 100 characters.");

            var order = await db.Commands.FirstOrDefaultAsync(c => c.ReferenceNumber == reference, cancellationToken);
            var customer = order is null ? null : await db.Customers.FindAsync([order.CustomerId], cancellationToken);
            if (!EmailAddress.TryNormalize(notice.Email, out var emailAddress))
                return Results.BadRequest("That email address does not look right.");
            var phone = PhoneNumber.Normalize(notice.Phone);
            var matches = customer is not null &&
                ((emailAddress.Length > 0 && customer.Email.ToLower() == emailAddress) ||
                 (phone is not null && customer.Phone == phone));

            if (order is null || customer is null || !matches)
                return Results.NotFound();

            if (order.PaymentStatus == "Payment submitted" &&
                string.Equals(order.PaymentReference, transactionId, StringComparison.OrdinalIgnoreCase))
                return Results.Ok(new { received = true, duplicate = true, emailQueued = false, smsQueued = false });
            if (order.PaymentStatus != "Unpaid")
                return Results.BadRequest("This payment is already being checked or confirmed.");
            if (await db.Commands.AnyAsync(c => c.Id != order.Id && c.PaymentReference == transactionId, cancellationToken))
                return Results.Conflict("This transaction ID is already linked to another order. Check it and try again.");

            order.PaymentReference = transactionId;
            order.PaymentStatus = "Payment submitted";
            order.UpdatedAt = DateTime.UtcNow;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                return Results.Conflict("This transaction ID is already linked to another order. Check it and try again.");
            }

            var notificationResult = notifications.QueuePaymentSubmitted(order, customer);
            var where = string.IsNullOrWhiteSpace(order.CountryName) ? "" : $" ({order.CountryName})";
            NotifyAdmin(emailQueue, config,
                $"Paiement soumis pour {order.ReferenceNumber}",
                $"<p>{WebUtility.HtmlEncode(customer.FullName)} indique avoir versé l’acompte pour la commande <strong>{WebUtility.HtmlEncode(order.ReferenceNumber)}</strong> ({Money(order.DepositAmount)}) par {WebUtility.HtmlEncode(order.PaymentMethod)}{where}.</p>" +
                $"<p>Identifiant de transaction : <strong>{WebUtility.HtmlEncode(order.PaymentReference)}</strong></p>" +
                "<p>Vérifiez-le dans vos relevés de paiement, puis cliquez sur <em>Confirmer l’acompte</em> dans la page Commandes de l’administration.</p>");
            await realtime.NotifyAsync(["commands"], cancellationToken);

            return Results.Ok(new
            {
                received = true,
                duplicate = false,
                emailQueued = notificationResult.EmailQueued,
                smsQueued = notificationResult.SmsQueued
            });
        }).RequireRateLimiting("checkout");
    }

    private static string Money(decimal v) =>
        v.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ') + " KMF";

    private static void NotifyAdmin(EmailNotificationQueue queue, IConfiguration config, string subject, string htmlBody)
    {
        var admin = config["Notifications:AdminEmail"];
        if (!EmailAddress.TryNormalize(admin, out var adminEmail) || adminEmail.Length == 0) adminEmail = OrderNotifications.DefaultAdminEmail;
        if (adminEmail.Length > 0)
            queue.TryEnqueue(new EmailNotification(
                adminEmail,
                "Beauty and Shine By Moucris",
                subject,
                $"<div lang='fr'><p><strong>Beauty and Shine By Moucris</strong></p>{htmlBody}</div>"));
    }
}
