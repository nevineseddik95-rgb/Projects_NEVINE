using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using productStore.Api.Data;
using productStore.Api.Endpoints;
using ProductStore.Api.Endpoints;
using ProductStore.Api.Middleware;
using ProductStore.Api.Models;
using ProductStore.Api.Services;
using Xunit;

namespace ProductStore.IntegrationTests;

public sealed class PayoutAndSeoTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Owner_can_edit_and_delete_viewer_admin_with_database_persistence()
    {
        using var created = await SendJson(HttpMethod.Post, "/admins", "Owner", new
        {
            username = "temporary-viewer",
            password = "InitialPass123!",
            phone = "+237 650 111 222"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = createdPayload.RootElement.GetProperty("id").GetGuid();

        using var updated = await SendJson(HttpMethod.Put, $"/admins/{id}", "Owner", new
        {
            username = "renamed-viewer",
            password = "UpdatedPass123!",
            phone = "+237650111223"
        });
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);

        var stored = await fixture.FindAdminAsync(id);
        Assert.NotNull(stored);
        Assert.Equal("renamed-viewer", stored.Username);
        Assert.Equal("+237650111223", stored.Phone);
        Assert.Equal("Viewer", stored.Role);
        var hasher = new Microsoft.AspNetCore.Identity.PasswordHasher<AdminUser>();
        Assert.Equal(Microsoft.AspNetCore.Identity.PasswordVerificationResult.Success,
            hasher.VerifyHashedPassword(stored, stored.PasswordHash, "UpdatedPass123!"));

        using var listed = await Send(HttpMethod.Get, "/admins", "Owner");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using var listedPayload = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        Assert.Contains(listedPayload.RootElement.EnumerateArray(),
            item => item.GetProperty("username").GetString() == "renamed-viewer"
                && item.GetProperty("phone").GetString() == "+237650111223");

        using var deleted = await Send(HttpMethod.Delete, $"/admins/{id}", "Owner");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Null(await fixture.FindAdminAsync(id));
    }

    [Fact]
    public async Task Owner_can_delete_viewer_with_orders_and_keep_commission_history()
    {
        using var created = await SendJson(HttpMethod.Post, "/admins", "Owner", new
        {
            username = "deleted-viewer",
            password = "InitialPass123!",
            phone = "+237650222333"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdPayload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var adminId = createdPayload.RootElement.GetProperty("id").GetGuid();
        var orderId = await fixture.AddOrderAsync(adminId, 250m, "Pending", 0m);

        try
        {
            using var forbidden = await Send(HttpMethod.Delete, $"/commissions/{orderId}", "Viewer");
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

            using var deleted = await Send(HttpMethod.Delete, $"/admins/{adminId}", "Owner");
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            Assert.Null(await fixture.FindAdminAsync(adminId));

            using var orderResponse = await Send(HttpMethod.Get, $"/commands/{orderId}", "Owner");
            Assert.Equal(HttpStatusCode.OK, orderResponse.StatusCode);
            var order = await orderResponse.Content.ReadFromJsonAsync<OrderResponse>();
            Assert.NotNull(order);
            Assert.Null(order.CreatedByAdminId);
            Assert.Equal("deleted-viewer", order.CreatedByAdminName);
            Assert.Equal("Viewer", order.CreatedByAdminRole);

            var commission = Assert.Single(await GetCommissions("Owner"), row => row.OrderId == orderId);
            Assert.Null(commission.AdminId);
            Assert.Equal("deleted-viewer", commission.AdminName);
            Assert.Equal("+237650222333", commission.AdminPhone);

            using var payout = await SendJson(HttpMethod.Post, $"/commissions/{orderId}/payment", "Owner",
                new { amount = 500m, note = "Cash after admin removal" });
            Assert.Equal(HttpStatusCode.OK, payout.StatusCode);
            var sms = fixture.TryTakeSms("+237650222333", order.ReferenceNumber);
            Assert.NotNull(sms);
            Assert.Contains("Commission payée", sms.Message);
            Assert.StartsWith("Beauty and Shine By Moucris\n", sms.Message);
            Assert.Contains(order.ReferenceNumber, sms.Message);

            using var removed = await Send(HttpMethod.Delete, $"/commissions/{orderId}", "Owner");
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            Assert.DoesNotContain(await GetCommissions("Owner"), row => row.OrderId == orderId);
            Assert.NotNull(await fixture.FindOrderAsync(orderId));

            using var rejectedPayout = await SendJson(HttpMethod.Post, $"/commissions/{orderId}/payment", "Owner",
                new { amount = 500m });
            Assert.Equal(HttpStatusCode.BadRequest, rejectedPayout.StatusCode);
        }
        finally
        {
            await fixture.RemoveOrderAsync(orderId);
        }
    }

    [Fact]
    public async Task Commission_paid_sms_queues_only_when_payment_becomes_full()
    {
        var orderId = await fixture.AddOrderAsync(ApiFixture.ViewerId, 300m, "Pending", 0m);
        try
        {
            using var orderResponse = await Send(HttpMethod.Get, $"/commands/{orderId}", "Owner");
            var order = await orderResponse.Content.ReadFromJsonAsync<OrderResponse>();
            Assert.NotNull(order);

            using var partial = await SendJson(HttpMethod.Post, $"/commissions/{orderId}/payment", "Owner",
                new { amount = 250m });
            Assert.Equal(HttpStatusCode.OK, partial.StatusCode);
            Assert.Null(fixture.TryTakeSms("+237650111222", order.ReferenceNumber));

            using var full = await SendJson(HttpMethod.Post, $"/commissions/{orderId}/payment", "Owner",
                new { amount = 500m, note = "Bank transfer" });
            Assert.Equal(HttpStatusCode.OK, full.StatusCode);
            var paidSms = fixture.TryTakeSms("+237650111222", order.ReferenceNumber);
            Assert.NotNull(paidSms);
            Assert.StartsWith("Beauty and Shine By Moucris\n", paidSms.Message);
            Assert.Contains("Commission : 500 KMF", paidSms.Message);
            Assert.Contains("Bank transfer", paidSms.Message);

            using var repeated = await SendJson(HttpMethod.Post, $"/commissions/{orderId}/payment", "Owner",
                new { amount = 500m });
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
            Assert.Null(fixture.TryTakeSms("+237650111222", order.ReferenceNumber));

            using var reversed = await SendJson(HttpMethod.Post, $"/commissions/{orderId}/payment", "Owner",
                new { amount = 0m });
            Assert.Equal(HttpStatusCode.OK, reversed.StatusCode);
            Assert.Null(fixture.TryTakeSms("+237650111222", order.ReferenceNumber));

            using var repaid = await SendJson(HttpMethod.Post, $"/commissions/{orderId}/payment", "Owner",
                new { amount = 500m });
            Assert.Equal(HttpStatusCode.OK, repaid.StatusCode);
            Assert.NotNull(fixture.TryTakeSms("+237650111222", order.ReferenceNumber));
        }
        finally
        {
            await fixture.RemoveOrderAsync(orderId);
        }
    }

    [Fact]
    public async Task Orders_can_be_deleted_in_every_status()
    {
        var ids = new List<Guid>();
        try
        {
            foreach (var status in new[] { "Pending", "Shipped", "Delivered" })
                ids.Add(await fixture.AddOrderAsync(ApiFixture.ViewerId, 100m, status, 0m));

            foreach (var id in ids)
            {
                using var deleted = await Send(HttpMethod.Delete, $"/commands/{id}", "Owner");
                Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
                Assert.Null(await fixture.FindOrderAsync(id));
                using var fetched = await Send(HttpMethod.Get, $"/commands/{id}", "Viewer");
                Assert.Equal(HttpStatusCode.NotFound, fetched.StatusCode);
            }

            using var listed = await Send(HttpMethod.Get, "/commands", "Owner");
            var orders = await listed.Content.ReadFromJsonAsync<List<OrderResponse>>();
            Assert.NotNull(orders);
            Assert.DoesNotContain(orders, order => ids.Contains(order.Id));
        }
        finally
        {
            foreach (var id in ids)
                await fixture.RemoveOrderAsync(id);
        }
    }

    [Fact]
    public async Task Only_owner_can_manage_admins_and_owner_account_is_protected()
    {
        using var viewerEdit = await SendJson(HttpMethod.Put, $"/admins/{ApiFixture.OtherViewerId}", "Viewer", new
        {
            username = "viewer-attempt",
            password = (string?)null
        });
        Assert.Equal(HttpStatusCode.Forbidden, viewerEdit.StatusCode);

        using var viewerDelete = await Send(HttpMethod.Delete, $"/admins/{ApiFixture.OtherViewerId}", "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, viewerDelete.StatusCode);

        using var ownerEdit = await SendJson(HttpMethod.Put, $"/admins/{ApiFixture.OwnerId}", "Owner", new
        {
            username = "owner-attempt",
            password = (string?)null
        });
        Assert.Equal(HttpStatusCode.BadRequest, ownerEdit.StatusCode);

        using var ownerDelete = await Send(HttpMethod.Delete, $"/admins/{ApiFixture.OwnerId}", "Owner");
        Assert.Equal(HttpStatusCode.BadRequest, ownerDelete.StatusCode);

        var owner = await fixture.FindAdminAsync(ApiFixture.OwnerId);
        Assert.NotNull(owner);
        Assert.Equal("owner", owner.Username);
        Assert.Equal("Owner", owner.Role);
    }

    [Fact]
    public async Task Owner_can_record_partial_full_and_reverse_a_payout()
    {
        var initial = await GetCommissions("Owner");
        var row = Assert.Single(initial, row => row.Status == "Pending");
        Assert.Equal("Unpaid", row.PayoutStatus);
        Assert.Equal(500m, row.OutstandingAmount);

        var partial = await SendJson(HttpMethod.Post, $"/commissions/{row.OrderId}/payment", "Owner",
            new { amount = 2m, note = "Cash partial" });
        Assert.Equal(HttpStatusCode.OK, partial.StatusCode);
        var partialBody = await partial.Content.ReadFromJsonAsync<CommissionResponse>();
        Assert.NotNull(partialBody);
        Assert.Equal(2m, partialBody.PaidAmount);
        Assert.Equal(498m, partialBody.OutstandingAmount);
        Assert.Equal("PartiallyPaid", partialBody.PayoutStatus);
        Assert.NotNull(partialBody.PaidAt);
        Assert.Equal("Cash partial", partialBody.PaymentNote);

        var full = await SendJson(HttpMethod.Post, $"/commissions/{row.OrderId}/payment", "Owner",
            new { amount = 500m, note = "Cash complete" });
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        var fullBody = await full.Content.ReadFromJsonAsync<CommissionResponse>();
        Assert.NotNull(fullBody);
        Assert.Equal("Paid", fullBody.PayoutStatus);
        Assert.Equal(0m, fullBody.OutstandingAmount);

        var reversed = await SendJson(HttpMethod.Post, $"/commissions/{row.OrderId}/payment", "Owner",
            new { amount = 0m, note = (string?)null });
        Assert.Equal(HttpStatusCode.OK, reversed.StatusCode);
        var reversedBody = await reversed.Content.ReadFromJsonAsync<CommissionResponse>();
        Assert.NotNull(reversedBody);
        Assert.Equal("Unpaid", reversedBody.PayoutStatus);
        Assert.Equal(0m, reversedBody.PaidAmount);
        Assert.Equal(500m, reversedBody.OutstandingAmount);
        Assert.Null(reversedBody.PaidAt);
    }

    [Fact]
    public async Task Payout_validation_rejects_invalid_amounts_and_long_notes()
    {
        var row = Assert.Single(await GetCommissions("Owner"), row => row.Status == "Pending");
        foreach (var body in new object[]
                 {
                     new { amount = -0.01m },
                     new { amount = 500.01m },
                     new { note = "Missing amount" },
                     new { amount = 1m, note = new string('x', 1001) }
                 })
        {
            var response = await SendJson(HttpMethod.Post, $"/commissions/{row.OrderId}/payment", "Owner", body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        var unchanged = Assert.Single(await GetCommissions("Owner"), row => row.Status == "Pending");
        Assert.Equal(0m, unchanged.PaidAmount);
        Assert.Equal("Unpaid", unchanged.PayoutStatus);
    }

    [Fact]
    public async Task Viewer_cannot_record_payouts_and_sees_only_own_commissions()
    {
        var rows = await GetCommissions("Viewer");
        var row = Assert.Single(rows);
        Assert.Equal(ApiFixture.ViewerId, row.AdminId);
        Assert.Equal("BS-VIEWER", row.ReferenceNumber);

        var otherRows = await GetCommissions("Viewer", ApiFixture.OtherViewerId);
        var otherRow = Assert.Single(otherRows);
        Assert.Equal(ApiFixture.OtherViewerId, otherRow.AdminId);
        Assert.Equal("BS-CANCELLED", otherRow.ReferenceNumber);

        var ownerRows = await GetCommissions("Owner");
        Assert.Equal(2, ownerRows.Count);
        Assert.Contains(ownerRows, item => item.OrderId == row.OrderId);
        Assert.Contains(ownerRows, item => item.OrderId == otherRow.OrderId);

        var response = await SendJson(HttpMethod.Post, $"/commissions/{row.OrderId}/payment", "Viewer",
            new { amount = 1m });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Cancelled_order_is_excluded_and_cannot_receive_a_payout()
    {
        var rows = await GetCommissions("Owner");
        var cancelled = Assert.Single(rows, row => row.Status == "Cancelled");
        Assert.False(cancelled.Eligible);
        Assert.Equal("Excluded", cancelled.PayoutStatus);
        Assert.Equal(0m, cancelled.CommissionAmount);
        Assert.Equal(0m, cancelled.OutstandingAmount);

        var response = await SendJson(HttpMethod.Post, $"/commissions/{cancelled.OrderId}/payment", "Owner",
            new { amount = 1m });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Commission_edits_enforce_owner_defaults_and_paid_amount_limits()
    {
        var orderId = await fixture.AddOrderAsync(ApiFixture.ViewerId, 100m, "Pending", 3m);
        try
        {
            var dto = ApiFixture.OrderSave(10m, 2m);
            var negative = await SendJson(HttpMethod.Put, $"/commands/{orderId}", "Owner",
                dto with { CommissionAmount = -1m });
            Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);

            var rejected = await SendJson(HttpMethod.Put, $"/commands/{orderId}", "Owner", dto);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

            var accepted = await SendJson(HttpMethod.Put, $"/commands/{orderId}", "Owner",
                dto with { Total = 200m, CommissionAmount = 10m });
            Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);

            var rows = await GetCommissions("Owner");
            var updated = Assert.Single(rows, row => row.OrderId == orderId);
            Assert.Equal(10m, updated.CommissionAmount);
            Assert.Equal(3m, updated.PaidAmount);
            Assert.Equal("PartiallyPaid", updated.PayoutStatus);

            var reset = await SendJson(HttpMethod.Put, $"/commands/{orderId}", "Owner",
                dto with { Total = 300m, CommissionAmount = null });
            Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
            var resetRow = Assert.Single(await GetCommissions("Owner"), row => row.OrderId == orderId);
            Assert.Equal(500m, resetRow.CommissionAmount);
            Assert.Equal(497m, resetRow.OutstandingAmount);
        }
        finally
        {
            await fixture.RemoveOrderAsync(orderId);
        }
    }

    [Fact]
    public async Task Viewer_creation_cannot_override_the_default_commission()
    {
        using var response = await SendJson(HttpMethod.Post, "/commands", "Viewer", ApiFixture.OrderSave(12500m, 1m));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await response.Content.ReadFromJsonAsync<OrderResponse>();
        Assert.NotNull(order);
        try
        {
            Assert.Equal(500m, order.CommissionAmount);
            Assert.Equal("Viewer", order.CreatedByAdminRole);
            Assert.NotNull(fixture.TryTakeEmail("customer@example.com"));
        }
        finally
        {
            await fixture.RemoveOrderAsync(order.Id);
        }
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Viewer")]
    public async Task Admin_order_total_is_calculated_from_product_price_and_quantity(string role)
    {
        using var response = await SendJson(HttpMethod.Post, "/commands", role, ApiFixture.OrderSave(1m, quantity: 3) with
        {
            GenreId = Guid.NewGuid(),
            ColorId = Guid.NewGuid(),
            SizeId = null,
            ImageUrl = "/wrong.jpg"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await response.Content.ReadFromJsonAsync<OrderResponse>();
        Assert.NotNull(order);
        try
        {
            Assert.Equal(3, order.Quantity);
            Assert.Equal(37500m, order.Total);
            Assert.Equal(15000m, order.DepositAmount);
            Assert.Equal(ApiFixture.GenreId, order.GenreId);
            Assert.Equal(ApiFixture.ColorId, order.ColorId);
            Assert.Equal(ApiFixture.SizeId, order.SizeId);
            Assert.Equal("/uploads/golden.jpg", order.ImageUrl);
        }
        finally
        {
            await fixture.RemoveOrderAsync(order.Id);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public async Task Admin_order_rejects_quantities_outside_the_allowed_range(int quantity)
    {
        using var response = await SendJson(HttpMethod.Post, "/commands", "Viewer", ApiFixture.OrderSave(1m, quantity: quantity));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Viewer")]
    public async Task Admin_order_rejects_deposit_below_40_percent_of_quantity_total(string role)
    {
        using var response = await SendJson(HttpMethod.Post, "/commands", role,
            ApiFixture.OrderSave(1m, quantity: 3, depositAmount: 14999m));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Admin_order_update_recalculates_minimum_deposit_when_quantity_changes()
    {
        using var created = await SendJson(HttpMethod.Post, "/commands", "Viewer", ApiFixture.OrderSave(12500m));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var order = await created.Content.ReadFromJsonAsync<OrderResponse>();
        Assert.NotNull(order);
        try
        {
            using var tooLow = await SendJson(HttpMethod.Put, $"/commands/{order.Id}", "Owner",
                ApiFixture.OrderSave(1m, quantity: 2, depositAmount: 5000m));
            Assert.Equal(HttpStatusCode.BadRequest, tooLow.StatusCode);

            using var accepted = await SendJson(HttpMethod.Put, $"/commands/{order.Id}", "Owner",
                ApiFixture.OrderSave(1m, quantity: 2, depositAmount: 10000m) with
                {
                    GenreId = Guid.NewGuid(),
                    ColorId = Guid.NewGuid(),
                    SizeId = null,
                    ImageUrl = "/wrong.jpg"
                });
            Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);

            using var storedResponse = await Send(HttpMethod.Get, $"/commands/{order.Id}", "Owner");
            var stored = await storedResponse.Content.ReadFromJsonAsync<OrderResponse>();
            Assert.NotNull(stored);
            Assert.Equal(2, stored.Quantity);
            Assert.Equal(25000m, stored.Total);
            Assert.Equal(10000m, stored.DepositAmount);
            Assert.Equal(ApiFixture.GenreId, stored.GenreId);
            Assert.Equal(ApiFixture.ColorId, stored.ColorId);
            Assert.Equal(ApiFixture.SizeId, stored.SizeId);
            Assert.Equal("/uploads/golden.jpg", stored.ImageUrl);
        }
        finally
        {
            await fixture.RemoveOrderAsync(order.Id);
        }
    }

    [Fact]
    public async Task Admin_order_customization_name_can_be_created_edited_and_cleared()
    {
        using var created = await SendJson(HttpMethod.Post, "/commands", "Viewer",
            ApiFixture.OrderSave(12500m, customizeName: "  Amina's bracelet  "));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var order = await created.Content.ReadFromJsonAsync<OrderResponse>();
        Assert.NotNull(order);
        try
        {
            Assert.Equal("Amina's bracelet", order.CustomizeName);

            using var updated = await SendJson(HttpMethod.Put, $"/commands/{order.Id}", "Owner",
                ApiFixture.OrderSave(12500m, customizeName: "  Personalized gift  "));
            Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);

            using var storedResponse = await Send(HttpMethod.Get, $"/commands/{order.Id}", "Owner");
            var stored = await storedResponse.Content.ReadFromJsonAsync<OrderResponse>();
            Assert.NotNull(stored);
            Assert.Equal("Personalized gift", stored.CustomizeName);

            using var tooLong = await SendJson(HttpMethod.Put, $"/commands/{order.Id}", "Owner",
                ApiFixture.OrderSave(12500m, customizeName: new string('x', 201)));
            Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

            using var cleared = await SendJson(HttpMethod.Put, $"/commands/{order.Id}", "Owner",
                ApiFixture.OrderSave(12500m, customizeName: "  "));
            Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
            using var clearedResponse = await Send(HttpMethod.Get, $"/commands/{order.Id}", "Owner");
            var clearedOrder = await clearedResponse.Content.ReadFromJsonAsync<OrderResponse>();
            Assert.NotNull(clearedOrder);
            Assert.Null(clearedOrder.CustomizeName);
        }
        finally
        {
            await fixture.RemoveOrderAsync(order.Id);
        }
    }

    [Fact]
    public async Task Owner_creation_has_no_commission_and_only_owner_can_edit_staff_commission()
    {
        using var created = await SendJson(HttpMethod.Post, "/commands", "Owner", ApiFixture.OrderSave(12500m, 900m));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ownerOrder = await created.Content.ReadFromJsonAsync<OrderResponse>();
        Assert.NotNull(ownerOrder);
        try
        {
            Assert.Equal(0m, ownerOrder.CommissionAmount);
            Assert.NotNull(fixture.TryTakeEmail("customer@example.com"));
        }
        finally
        {
            await fixture.RemoveOrderAsync(ownerOrder.Id);
        }

        var staffOrderId = await fixture.AddOrderAsync(ApiFixture.ViewerId, 12500m, "Pending", 0m);
        try
        {
            var ownerEdit = await SendJson(HttpMethod.Put, $"/commands/{staffOrderId}", "Owner",
                ApiFixture.OrderSave(15000m, 725m, 2));
            Assert.Equal(HttpStatusCode.NoContent, ownerEdit.StatusCode);

            var viewerEdit = await SendJson(HttpMethod.Put, $"/commands/{staffOrderId}", "Viewer",
                ApiFixture.OrderSave(16000m, 1m, 3));
            Assert.Equal(HttpStatusCode.Forbidden, viewerEdit.StatusCode);

            var updated = Assert.Single(await GetCommissions("Owner"), row => row.OrderId == staffOrderId);
            Assert.Equal(725m, updated.CommissionAmount);
            Assert.Equal(25000m, updated.OrderTotal);
            using var orderResponse = await Send(HttpMethod.Get, $"/commands/{staffOrderId}", "Owner");
            var updatedOrder = await orderResponse.Content.ReadFromJsonAsync<OrderResponse>();
            Assert.NotNull(updatedOrder);
            Assert.Equal(2, updatedOrder.Quantity);
            Assert.Equal(25000m, updatedOrder.Total);
        }
        finally
        {
            await fixture.RemoveOrderAsync(staffOrderId);
        }
    }

    [Fact]
    public async Task Admin_created_order_queues_customer_and_admin_emails()
    {
        using var response = await SendJson(HttpMethod.Post, "/commands", "Viewer", new
        {
            customerId = ApiFixture.CustomerId,
            productId = ApiFixture.ProductId,
            genreId = ApiFixture.GenreId,
            colorId = ApiFixture.ColorId,
            sizeId = ApiFixture.SizeId,
            deliveryAddress = "Douala",
            date = new DateOnly(2026, 11, 28),
            total = 12500m,
            note = (string?)null,
            imageUrl = "/uploads/golden.jpg",
            depositAmount = 5000m,
            paymentReference = (string?)null,
            trackingNumber = (string?)null
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await response.Content.ReadFromJsonAsync<OrderResponse>();
        Assert.NotNull(order);

        var adminEmail = fixture.TryTakeEmail("mouayadmohamed8@gmail.com", order.ReferenceNumber);
        Assert.NotNull(adminEmail);
        Assert.Equal("Beauty and Shine By Moucris", adminEmail.ToName);
        Assert.StartsWith("Nouvelle commande", adminEmail.Subject);
        Assert.Contains(order.ReferenceNumber, adminEmail.Subject);
        Assert.Contains("<div lang=\"fr\"", adminEmail.HtmlBody);
        Assert.Contains("Beauty and Shine By Moucris", adminEmail.HtmlBody);
        Assert.Contains("Nouvelle commande", adminEmail.HtmlBody);
        Assert.Contains("Test Customer", adminEmail.HtmlBody);
        Assert.Contains("customer@example.com", adminEmail.HtmlBody);
        Assert.Contains("Golden &lt;Bracelet&gt;", adminEmail.HtmlBody);
        Assert.Contains("staff-one", adminEmail.HtmlBody);
        Assert.Contains("En attente", adminEmail.HtmlBody);
        Assert.Contains("Non payée", WebUtility.HtmlDecode(adminEmail.HtmlBody));
        Assert.DoesNotContain("New order", adminEmail.HtmlBody);

        var email = fixture.TryTakeEmail("customer@example.com");
        Assert.NotNull(email);
        Assert.Equal("Test Customer", email.ToName);
        Assert.StartsWith("Commande reçue", email.Subject);
        Assert.Contains(order.ReferenceNumber, email.Subject);
        Assert.Contains("<div lang=\"fr\"", email.HtmlBody);
        Assert.Contains("Beauty and Shine By Moucris", email.HtmlBody);
        Assert.Contains("Bonjour Test", email.HtmlBody);
        Assert.Contains("Statut : En attente", email.HtmlBody);
        Assert.Contains("En attente", email.HtmlBody);
        Assert.Contains("Non payée", WebUtility.HtmlDecode(email.HtmlBody));
        Assert.Contains("Golden &lt;Bracelet&gt;", email.HtmlBody);
        Assert.Contains("Douala", email.HtmlBody);
        Assert.DoesNotContain("Hello ", email.HtmlBody);
    }

    [Fact]
    public async Task Customer_emails_are_plain_notes_while_the_owner_keeps_the_tables()
    {
        const string email = "plain-mailing@example.com";
        using var checkout = await SendJson(HttpMethod.Post, "/checkout", "Owner", new
        {
            fullName = "Amina Saïd",
            email,
            phone = "+269 321 55 66",
            smsUpdates = false,
            deliveryAddress = "Moroni",
            depositAmount = 5000m,
            paymentMethod = "MVola",
            items = new[] { new { productId = ApiFixture.ProductId, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        using var payload = JsonDocument.Parse(await checkout.Content.ReadAsStringAsync());
        var reference = payload.RootElement.GetProperty("reference").GetString();
        Assert.NotNull(reference);

        // A table or a link is what the spam filters score as a campaign: the customer note stays plain prose.
        // The owner mailbox is whitelisted, so the admin copy keeps its structured tables.
        var adminEmail = fixture.TryTakeEmail("mouayadmohamed8@gmail.com", reference);
        Assert.NotNull(adminEmail);
        Assert.Contains("<table", adminEmail.HtmlBody);

        var customerEmail = fixture.TryTakeEmail(email, reference);
        Assert.NotNull(customerEmail);
        Assert.DoesNotContain("<table", customerEmail.HtmlBody);
        Assert.DoesNotContain("<a ", customerEmail.HtmlBody);
        Assert.DoesNotContain("<h2", customerEmail.HtmlBody);
        Assert.Contains(reference, customerEmail.HtmlBody);
        Assert.Contains("Bonjour Amina", customerEmail.HtmlBody);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Viewer")]
    public async Task Staff_can_create_a_customer_during_order_entry(string role)
    {
        var email = $"{role.ToLowerInvariant()}-order-customer@example.com";
        using var response = await SendJson(HttpMethod.Post, "/customers", role, new
        {
            fullName = $"  {role} Order Customer  ",
            email = email.ToUpperInvariant(),
            phone = " +269 321 2345 ",
            address = " Moroni "
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var customer = await response.Content.ReadFromJsonAsync<productStore.Api.Models.Customer>();
        Assert.NotNull(customer);
        Assert.Equal($"{role} Order Customer", customer.FullName);
        Assert.Equal(email, customer.Email);
        Assert.Equal("+269 321 2345", customer.Phone);
        Assert.Equal("Moroni", customer.Address);

        using var storedResponse = await Send(HttpMethod.Get, $"/customers/{customer.Id}", role);
        Assert.Equal(HttpStatusCode.OK, storedResponse.StatusCode);
        var stored = await storedResponse.Content.ReadFromJsonAsync<productStore.Api.Models.Customer>();
        Assert.NotNull(stored);
        Assert.Equal(customer.Id, stored.Id);
        Assert.Equal(customer.Email, stored.Email);
    }

    [Fact]
    public async Task Viewer_customer_creation_does_not_allow_other_customer_writes()
    {
        using var created = await SendJson(HttpMethod.Post, "/customers", "Viewer", new
        {
            fullName = "Viewer Order Customer",
            email = "viewer-write-limits@example.com",
            phone = (string?)null,
            address = (string?)null
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var customer = await created.Content.ReadFromJsonAsync<productStore.Api.Models.Customer>();
        Assert.NotNull(customer);

        using var updated = await SendJson(HttpMethod.Put, $"/customers/{customer.Id}", "Viewer", new
        {
            fullName = "Changed Customer",
            email = customer.Email,
            phone = (string?)null,
            address = (string?)null
        });
        Assert.Equal(HttpStatusCode.Forbidden, updated.StatusCode);

        using var deleted = await Send(HttpMethod.Delete, $"/customers/{customer.Id}", "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, deleted.StatusCode);

        using var anonymous = await SendJson(HttpMethod.Post, "/customers", "", new
        {
            fullName = "Anonymous Customer",
            email = "anonymous-customer@example.com",
            phone = (string?)null,
            address = (string?)null
        });
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var storedResponse = await Send(HttpMethod.Get, $"/customers/{customer.Id}", "Owner");
        Assert.Equal(HttpStatusCode.OK, storedResponse.StatusCode);
        var stored = await storedResponse.Content.ReadFromJsonAsync<productStore.Api.Models.Customer>();
        Assert.NotNull(stored);
        Assert.Equal("Viewer Order Customer", stored.FullName);
    }

    [Fact]
    public async Task Checkout_allows_same_email_with_different_names_and_details()
    {
        const string email = "repeat@example.com";
        var first = await SendJson(HttpMethod.Post, "/checkout", "Owner", new
        {
            fullName = "Alice One",
            email,
            phone = "+269 321 2345",
            smsUpdates = false,
            deliveryAddress = "Douala",
            depositAmount = 5000m,
            paymentMethod = "MVola",
            items = new[] { new { productId = ApiFixture.ProductId, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var firstPayload = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var firstReference = firstPayload.RootElement.GetProperty("reference").GetString();
        Assert.NotNull(firstReference);
        var firstAdminEmail = fixture.TryTakeEmail("mouayadmohamed8@gmail.com", firstReference);
        Assert.NotNull(firstAdminEmail);
        Assert.Equal("Beauty and Shine By Moucris", firstAdminEmail.ToName);
        Assert.StartsWith("Nouvelle commande", firstAdminEmail.Subject);
        Assert.Contains("Beauty and Shine By Moucris", firstAdminEmail.HtmlBody);
        Assert.Contains("Alice One", firstAdminEmail.HtmlBody);
        Assert.Contains("Douala", firstAdminEmail.HtmlBody);
        Assert.Contains("Boutique en ligne", firstAdminEmail.HtmlBody);
        Assert.DoesNotContain("Storefront", firstAdminEmail.HtmlBody);

        var second = await SendJson(HttpMethod.Post, "/checkout", "Owner", new
        {
            fullName = "Bob Two",
            email,
            phone = "+269 321 2346",
            smsUpdates = true,
            deliveryAddress = "Yaounde",
            depositAmount = 5000m,
            paymentMethod = "MVola",
            items = new[] { new { productId = ApiFixture.ProductId, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        using var secondPayload = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        var secondReference = secondPayload.RootElement.GetProperty("reference").GetString();
        Assert.NotNull(secondReference);
        var secondAdminEmail = fixture.TryTakeEmail("mouayadmohamed8@gmail.com", secondReference);
        Assert.NotNull(secondAdminEmail);
        Assert.Equal("Beauty and Shine By Moucris", secondAdminEmail.ToName);
        Assert.Contains("Beauty and Shine By Moucris", secondAdminEmail.HtmlBody);
        Assert.Contains("Bob Two", secondAdminEmail.HtmlBody);
        Assert.Contains("Yaounde", secondAdminEmail.HtmlBody);

        var customerSms = fixture.TryTakeSms("+2693212346", secondReference);
        Assert.NotNull(customerSms);
        Assert.StartsWith("Beauty and Shine By Moucris\n", customerSms.Message);
        Assert.Contains("Commande reçue", customerSms.Message);
        Assert.Contains("Statut : En attente | Paiement : Non payée", customerSms.Message);
        Assert.Contains("Articles : Golden <Bracelet>", customerSms.Message);
        Assert.Contains("Total : 12 500 KMF | Acompte : 5 000 KMF | Solde : 7 500 KMF", customerSms.Message);
        Assert.Contains("Conservez cette référence pour le suivi.", customerSms.Message);
        Assert.Contains(secondReference, customerSms.Message);

        using var customersResponse = await Send(HttpMethod.Get, "/customers", "Owner");
        Assert.Equal(HttpStatusCode.OK, customersResponse.StatusCode);
        var customers = await customersResponse.Content.ReadFromJsonAsync<List<productStore.Api.Models.Customer>>();
        Assert.NotNull(customers);
        var matching = customers.Where(c => c.Email == email).OrderBy(c => c.FullName).ToList();
        Assert.Equal(new[] { "Alice One", "Bob Two" }, matching.Select(c => c.FullName));
        Assert.Equal("Douala", matching[0].Address);
        Assert.Equal("Yaounde", matching[1].Address);
        Assert.NotEqual(matching[0].Id, matching[1].Id);

        using var ordersResponse = await Send(HttpMethod.Get, "/commands", "Owner");
        Assert.Equal(HttpStatusCode.OK, ordersResponse.StatusCode);
        var orders = await ordersResponse.Content.ReadFromJsonAsync<List<OrderResponse>>();
        Assert.NotNull(orders);
        Assert.Contains(orders, order => order.CustomerName == "Alice One" && order.DeliveryAddress == "Douala");
        Assert.Contains(orders, order => order.CustomerName == "Bob Two" && order.DeliveryAddress == "Yaounde");
    }

    [Fact]
    public async Task Order_email_and_sms_notifications_use_french_through_the_full_workflow()
    {
        const string email = "french-notifications@example.com";
        const string phone = "+2693212399";
        using var checkout = await SendJson(HttpMethod.Post, "/checkout", "Owner", new
        {
            fullName = "Cliente Française",
            email,
            phone,
            smsUpdates = true,
            deliveryAddress = "Moroni",
            depositAmount = 5000m,
            paymentMethod = "MVola",
            items = new[] { new { productId = ApiFixture.ProductId, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        using var checkoutPayload = JsonDocument.Parse(await checkout.Content.ReadAsStringAsync());
        var reference = checkoutPayload.RootElement.GetProperty("reference").GetString();
        Assert.NotNull(reference);

        var createdAdminEmail = fixture.TryTakeEmail("mouayadmohamed8@gmail.com", reference);
        Assert.NotNull(createdAdminEmail);
        Assert.StartsWith("Nouvelle commande", createdAdminEmail.Subject);
        Assert.Contains("Boutique en ligne", createdAdminEmail.HtmlBody);

        var createdEmail = fixture.TryTakeEmail(email, reference);
        Assert.NotNull(createdEmail);
        Assert.Equal($"Commande reçue - {reference}", createdEmail.Subject);
        Assert.Contains("Nous avons bien reçu votre commande", WebUtility.HtmlDecode(createdEmail.HtmlBody));
        Assert.Contains("Bonjour Cliente", WebUtility.HtmlDecode(createdEmail.HtmlBody));
        Assert.Contains("Statut : En attente", createdEmail.HtmlBody);
        Assert.Contains("En attente", createdEmail.HtmlBody);
        Assert.Contains("Non payée", WebUtility.HtmlDecode(createdEmail.HtmlBody));

        var createdSms = fixture.TryTakeSms(phone, reference);
        Assert.NotNull(createdSms);
        Assert.Contains("Commande reçue", createdSms.Message);
        Assert.Contains("Statut : En attente | Paiement : Non payée", createdSms.Message);

        using var ordersResponse = await Send(HttpMethod.Get, "/commands", "Owner");
        Assert.Equal(HttpStatusCode.OK, ordersResponse.StatusCode);
        var orders = await ordersResponse.Content.ReadFromJsonAsync<List<OrderResponse>>();
        Assert.NotNull(orders);
        var order = Assert.Single(orders, row => row.ReferenceNumber == reference);

        try
        {
            using var payment = await SendJson(HttpMethod.Post, $"/checkout/{reference}/payment", "Owner", new
            {
                email,
                phone,
                transactionId = "MVOLA-FR-001"
            });
            Assert.Equal(HttpStatusCode.OK, payment.StatusCode);

            var paymentEmails = new List<EmailNotification>();
            while (fixture.EmailQueue.TryRead(out var queuedEmail))
                paymentEmails.Add(queuedEmail);
            var paymentEmail = Assert.Single(paymentEmails,
                item => item.ToEmail == email && item.Subject.Contains(reference, StringComparison.Ordinal));
            Assert.Equal($"Paiement reçu, vérification en cours - {reference}", paymentEmail.Subject);
            Assert.Contains("Nous avons reçu votre identifiant de transaction", WebUtility.HtmlDecode(paymentEmail.HtmlBody));
            Assert.Contains("Paiement soumis", paymentEmail.HtmlBody);
            Assert.Contains("Identifiant de transaction", paymentEmail.HtmlBody);
            Assert.Contains("MVOLA-FR-001", paymentEmail.HtmlBody);

            var paymentSms = fixture.TryTakeSms(phone, reference);
            Assert.NotNull(paymentSms);
            Assert.Contains("Paiement reçu, vérification en cours", paymentSms.Message);
            Assert.Contains("Paiement : Paiement soumis", paymentSms.Message);
            Assert.Contains("Transaction : MVOLA-FR-001", paymentSms.Message);

            var paymentAdminEmail = Assert.Single(paymentEmails,
                item => item.ToEmail == "mouayadmohamed8@gmail.com" && item.Subject.Contains(reference, StringComparison.Ordinal));
            Assert.Equal($"Paiement soumis pour {reference}", paymentAdminEmail.Subject);
            Assert.Contains("indique avoir versé l’acompte", WebUtility.HtmlDecode(paymentAdminEmail.HtmlBody));
            Assert.Contains("Identifiant de transaction", paymentAdminEmail.HtmlBody);
            Assert.Contains("Vérifiez-le dans vos relevés de paiement", WebUtility.HtmlDecode(paymentAdminEmail.HtmlBody));
            Assert.Contains("Confirmer l’acompte", WebUtility.HtmlDecode(paymentAdminEmail.HtmlBody));

            using var confirmed = await SendJson(HttpMethod.Post, $"/commands/{order.Id}/confirm-payment", "Owner", new { });
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            var confirmedEmail = fixture.TryTakeEmail(email, reference);
            Assert.NotNull(confirmedEmail);
            Assert.Equal($"Acompte confirmé - {reference}", confirmedEmail.Subject);
            Assert.Contains("Votre acompte est confirmé", WebUtility.HtmlDecode(confirmedEmail.HtmlBody));
            Assert.Contains("Acompte payé", WebUtility.HtmlDecode(confirmedEmail.HtmlBody));
            var confirmedSms = fixture.TryTakeSms(phone, reference);
            Assert.NotNull(confirmedSms);
            Assert.Contains("Acompte confirmé", confirmedSms.Message);
            Assert.Contains("Paiement : Acompte payé", confirmedSms.Message);

            using var processing = await SendJson(HttpMethod.Post, $"/commands/{order.Id}/status", "Owner", new { status = "Processing" });
            Assert.Equal(HttpStatusCode.OK, processing.StatusCode);
            var processingEmail = fixture.TryTakeEmail(email, reference);
            Assert.NotNull(processingEmail);
            Assert.Equal($"Mise à jour de commande : En traitement - {reference}", processingEmail.Subject);
            Assert.Contains("Le statut de votre commande est passé de En attente à En traitement.", WebUtility.HtmlDecode(processingEmail.HtmlBody));
            Assert.Contains("Statut modifié : En attente → En traitement.", WebUtility.HtmlDecode(processingEmail.HtmlBody));
            var processingSms = fixture.TryTakeSms(phone, reference);
            Assert.NotNull(processingSms);
            Assert.Contains("Statut : En traitement | Paiement : Acompte payé", processingSms.Message);
            Assert.Contains("Mise à jour : Statut modifié : En attente → En traitement.", processingSms.Message);

            using var shipped = await SendJson(HttpMethod.Post, $"/commands/{order.Id}/status", "Owner", new { status = "Shipped" });
            Assert.Equal(HttpStatusCode.OK, shipped.StatusCode);
            using var shippedPayload = JsonDocument.Parse(await shipped.Content.ReadAsStringAsync());
            var tracking = shippedPayload.RootElement.GetProperty("trackingNumber").GetString();
            Assert.False(string.IsNullOrWhiteSpace(tracking));
            var shippedEmail = fixture.TryTakeEmail(email, reference);
            Assert.NotNull(shippedEmail);
            Assert.Equal($"Mise à jour de commande : Expédiée - {reference}", shippedEmail.Subject);
            // The plain note HTML-encodes accents, so the label is checked on the decoded body like the phrases above.
            Assert.Contains("Numéro de suivi", WebUtility.HtmlDecode(shippedEmail.HtmlBody));
            Assert.Contains(tracking!, shippedEmail.HtmlBody);
            var shippedSms = fixture.TryTakeSms(phone, reference);
            Assert.NotNull(shippedSms);
            Assert.Contains($"Suivi : {tracking}", shippedSms.Message);

            using var paid = await SendJson(HttpMethod.Post, $"/commands/{order.Id}/mark-paid-in-full", "Owner", new { });
            Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
            var paidEmail = fixture.TryTakeEmail(email, reference);
            Assert.NotNull(paidEmail);
            Assert.Equal($"Paiement complet - {reference}", paidEmail.Subject);
            Assert.Contains("Votre paiement est complet. Merci.", paidEmail.HtmlBody);
            Assert.Contains("Payée en totalité", WebUtility.HtmlDecode(paidEmail.HtmlBody));
            var paidSms = fixture.TryTakeSms(phone, reference);
            Assert.NotNull(paidSms);
            Assert.Contains("Paiement complet", paidSms.Message);
            Assert.Contains("Paiement : Payée en totalité", paidSms.Message);

            using var delivered = await SendJson(HttpMethod.Post, $"/commands/{order.Id}/status", "Owner", new { status = "Delivered" });
            Assert.Equal(HttpStatusCode.OK, delivered.StatusCode);
            var deliveredEmail = fixture.TryTakeEmail(email, reference);
            Assert.NotNull(deliveredEmail);
            Assert.Equal($"Commande livrée - {reference}", deliveredEmail.Subject);
            Assert.Contains("Votre commande est passée du statut Expédiée à Livrée.", WebUtility.HtmlDecode(deliveredEmail.HtmlBody));
            Assert.Contains("Merci d’avoir acheté chez Beauty and Shine By Moucris.", WebUtility.HtmlDecode(deliveredEmail.HtmlBody));
            var deliveredSms = fixture.TryTakeSms(phone, reference);
            Assert.NotNull(deliveredSms);
            Assert.Contains("Commande livrée", deliveredSms.Message);
            Assert.Contains("Statut : Livrée | Paiement : Payée en totalité", deliveredSms.Message);
        }
        finally
        {
            await fixture.RemoveOrderAsync(order.Id);
        }
    }

    [Fact]
    public async Task Sitemap_contains_public_home_and_product_urls()
    {
        using var response = await fixture.Client.GetAsync("/sitemap.xml");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/xml", response.Content.Headers.ContentType?.MediaType);
        var xml = XDocument.Parse(await response.Content.ReadAsStringAsync());
        XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
        var locations = xml.Descendants(ns + "loc").Select(item => item.Value).ToList();
        Assert.Contains("https://example.test/", locations);
        Assert.Contains($"https://example.test/product/{ApiFixture.ProductId}", locations);
    }

    [Fact]
    public async Task Home_page_metadata_uses_the_current_brand_name()
    {
        using var response = await fixture.Client.GetAsync("/index.html");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("<title>Beauty and Shine By Moucris |", html);
        Assert.Contains("<meta property=\"og:site_name\" content=\"Beauty and Shine By Moucris\">", html);
        Assert.Contains("\"@type\":\"Store\",\"name\":\"Beauty and Shine By Moucris\"", html);
        Assert.DoesNotContain("Beauty &amp; Shine", html);
    }

    [Fact]
    public async Task Product_html_defaults_to_french_with_localized_metadata_json_ld_and_crawler_text()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/product/{ApiFixture.ProductId}");
        using var response = await fixture.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoCache);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("<html lang=\"fr\"", html);
        Assert.Contains("<title>Golden &lt;Bracelet&gt; | Beauty and Shine By Moucris</title>", html);
        Assert.Contains("<link rel=\"canonical\" href=\"https://example.test/product/", html);
        var descriptionTag = Regex.Match(html, "<meta name=\"description\"[^>]*>").Value;
        Assert.True(html.Contains("D&#233;couvrez Golden &lt;Bracelet&gt;"), descriptionTag);
        Assert.Contains("<app-root><main class=\"shop product-page\">", html);
        Assert.Contains("<h1>Golden &lt;Bracelet&gt;</h1>", html);
        Assert.Contains("Voir la collection", html);
        Assert.DoesNotContain("<title>Golden <Bracelet>", html);

        var match = Regex.Match(html,
            "<script type=\"application/ld\\+json\" id=\"product-structured-data\">([\\s\\S]*?)</script>");
        Assert.True(match.Success);
        using var structured = JsonDocument.Parse(match.Groups[1].Value);
        Assert.True(structured.RootElement.TryGetProperty("@type", out _), match.Groups[1].Value);
        Assert.Equal("Product", structured.RootElement.GetProperty("@type").GetString());
        Assert.Equal("Golden <Bracelet>", structured.RootElement.GetProperty("name").GetString());
        Assert.Equal("Beauty and Shine By Moucris", structured.RootElement.GetProperty("brand").GetProperty("name").GetString());
        Assert.Equal("12500.00", structured.RootElement.GetProperty("offers").GetProperty("price").GetString());
        Assert.Equal("KMF", structured.RootElement.GetProperty("offers").GetProperty("priceCurrency").GetString());
    }

    [Fact]
    public async Task Product_html_honors_an_english_accept_language_header()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/product/{ApiFixture.ProductId}");
        request.Headers.Add("Accept-Language", "en-US,en;q=0.9");
        using var response = await fixture.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("<html lang=\"en\"", html);
        Assert.Contains("Discover Golden &lt;Bracelet&gt;", html);
        Assert.Contains("View the collection", html);
    }

    [Fact]
    public async Task Product_endpoint_returns_navigation_names_for_the_client_page()
    {
        using var response = await fixture.Client.GetAsync($"/api/products/{ApiFixture.ProductId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var product = await response.Content.ReadFromJsonAsync<JsonDocument>();
        Assert.NotNull(product);
        var item = product.RootElement;
        Assert.Equal("Bracelet", item.GetProperty("genre").GetString());
        Assert.Equal("Gold", item.GetProperty("color").GetString());
        Assert.Equal("Medium", item.GetProperty("size").GetString());
    }

    [Fact]
    public async Task Private_pages_have_noindex_headers_and_public_pages_do_not()
    {
        foreach (var path in new[] { "/admin", "/admin/orders", "/cart/", "/checkout", "/favorites" })
        {
            using var response = await fixture.Client.GetAsync(path);
            Assert.Equal("noindex, nofollow", response.Headers.GetValues("X-Robots-Tag").Single());
        }

        using var publicResponse = await fixture.Client.GetAsync("/robots.txt");
        Assert.Equal(HttpStatusCode.OK, publicResponse.StatusCode);
        Assert.False(publicResponse.Headers.Contains("X-Robots-Tag"));
        var robots = await publicResponse.Content.ReadAsStringAsync();
        Assert.Contains("Sitemap: https://beautyandshine.up.railway.app/sitemap.xml", robots);
        Assert.Contains("Disallow: /admin", robots);
    }

    [Fact]
    public void Commission_projection_translates_with_the_postgresql_provider()
    {
        var options = new DbContextOptionsBuilder<ProductStoreContext>()
            .UseNpgsql("Host=localhost;Database=verification;Username=verification;Password=verification")
            .Options;
        using var db = new ProductStoreContext(options);
        var method = typeof(CommandsEndpoints).GetMethod("QueryCommissions", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        var query = (IQueryable<CommissionResponse>)method.Invoke(null,
            new object?[] { db, ApiFixture.ViewerId, ApiFixture.ViewerOrderId })!;
        var sql = query.ToQueryString();
        Assert.Contains("LEFT JOIN", sql);
        Assert.Contains("\"CommissionPaidAmount\"", sql);
        Assert.Contains("\"CommissionPaymentNote\"", sql);
    }

    private async Task<List<CommissionResponse>> GetCommissions(string role, Guid? adminId = null)
    {
        using var request = CreateRequest(HttpMethod.Get, "/commissions", role, adminId);
        using var response = await fixture.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = await response.Content.ReadFromJsonAsync<List<CommissionResponse>>();
        Assert.NotNull(rows);
        return rows;
    }

    private async Task<HttpResponseMessage> SendJson(HttpMethod method, string path, string role, object body)
    {
        using var request = CreateRequest(method, path, role);
        request.Content = JsonContent.Create(body);
        return await fixture.Client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string role)
    {
        using var request = CreateRequest(method, path, role);
        return await fixture.Client.SendAsync(request);
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string path, string role, Guid? adminId = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Test-Role", role);
        request.Headers.Add("X-Test-Id", (adminId ?? (role == "Owner" ? ApiFixture.OwnerId : ApiFixture.ViewerId)).ToString());
        return request;
    }
}

public sealed class ApiFixture : IAsyncLifetime
{
    public static readonly Guid OwnerId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid ViewerId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid OtherViewerId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid CustomerId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid GenreId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    public static readonly Guid OtherGenreId = Guid.Parse("55555556-5555-5555-5555-555555555555");
    public static readonly Guid ColorId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    public static readonly Guid SizeId = Guid.Parse("77777777-7777-7777-7777-777777777777");
    public static readonly Guid ProductId = Guid.Parse("88888888-8888-8888-8888-888888888888");
    public static readonly Guid ViewerOrderId = Guid.Parse("99999999-9999-9999-9999-999999999999");

    public HttpClient Client { get; private set; } = null!;
    public EmailNotificationQueue EmailQueue { get; private set; } = null!;
    public SmsNotificationQueue SmsQueue { get; private set; } = null!;
    public RecordingEmailSender SentEmails { get; private set; } = null!;
    private WebApplication app = null!;
    private SqliteConnection connection = null!;
    private string contentRoot = null!;

    public async Task InitializeAsync()
    {
        contentRoot = Path.Combine(Path.GetTempPath(), $"beauty-shine-tests-{Guid.NewGuid():N}");
        var wwwroot = Path.Combine(contentRoot, "wwwroot");
        Directory.CreateDirectory(wwwroot);
        File.Copy(FindFrontendFile("index.html"), Path.Combine(wwwroot, "index.html"));
        File.Copy(FindFrontendFile("robots.txt"), Path.Combine(wwwroot, "robots.txt"));

        connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = contentRoot,
            EnvironmentName = "Testing"
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seo:CanonicalOrigin"] = "https://example.test",
            ["Notifications:AdminEmail"] = "mouayadmohamed8@gmail.com",
            ["Sms:Provider"] = "Vonage"
        });
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<ProductStoreContext>(options => options.UseSqlite(connection));
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy("Owner", policy => policy.RequireRole("Owner"));
            options.AddPolicy("Staff", policy => policy.RequireRole("Owner", "Viewer"));
        });
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<AdminChangeNotifier>();
        builder.Services.AddRateLimiter(options =>
            options.AddPolicy("checkout", _ => RateLimitPartition.GetNoLimiter<string>("test")));
        builder.Services.AddSingleton<EmailNotificationQueue>();
        builder.Services.AddSingleton<SmsNotificationQueue>();
        builder.Services.AddSingleton<OrderNotifications>();
        // The backup service reaches IEmailSender directly; record what it sends instead of going to the network.
        SentEmails = new RecordingEmailSender();
        builder.Services.AddSingleton<IEmailSender>(SentEmails);
        builder.Services.AddScoped<DailyBackupService>();

        app = builder.Build();
        EmailQueue = app.Services.GetRequiredService<EmailNotificationQueue>();
        SmsQueue = app.Services.GetRequiredService<SmsNotificationQueue>();
        app.UsePathBase("/api");
        app.UseRouting();
        app.UseSearchEngineHeaders();
        app.UseStaticFiles();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseStaffWriteGuard();
        app.MapAdminsEndpoints();
        app.MapCommandsEndpoints();
        app.MapCheckoutEndpoints();
        app.MapCustomersEndpoints();
        app.MapProductsEndpoints();
        app.MapMaterialsEndpPoints();
        app.MapProductGroupsEndpPoints();
        app.MapCountriesEndpPoints();
        app.MapPaymentMethodsEndpPoints();
        app.MapSeoEndpoints();
        app.MapBackupEndpoints();
        await app.StartAsync();
        Client = app.GetTestClient();

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductStoreContext>();
        await db.Database.EnsureCreatedAsync();
        db.AddRange(
            new AdminUser { Id = OwnerId, Username = "owner", Role = "Owner" },
            new AdminUser { Id = ViewerId, Username = "staff-one", Role = "Viewer", Phone = "+237650111222" },
            new AdminUser { Id = OtherViewerId, Username = "staff-two", Role = "Viewer", Phone = "+237650333444" },
            new productStore.Api.Models.Customer { Id = CustomerId, FullName = "Test Customer", Email = "CUSTOMER@Example.com" },
            new Genre { Id = GenreId, Name = "Bracelet" },
            new Genre { Id = OtherGenreId, Name = "Necklace" },
            new Color { Id = ColorId, Name = "Gold" },
            new Size { Id = SizeId, Name = "Medium" },
            new Product
            {
                Id = ProductId,
                Model = "Golden <Bracelet>",
                GenreId = GenreId,
                ColorId = ColorId,
                SizeId = SizeId,
                Price = 12500m,
                ReleaseDate = new DateOnly(2026, 11, 1),
                ImageUrl = "/uploads/golden.jpg"
            });
        db.Commands.AddRange(
            Command(ViewerOrderId, "BS-VIEWER", ViewerId, 100.20m, "Pending", 500m),
            Command(Guid.NewGuid(), "BS-OWNER", OwnerId, 200m, "Pending", 0m),
            Command(Guid.NewGuid(), "BS-CANCELLED", OtherViewerId, 40m, "Cancelled", 500m));
        await db.SaveChangesAsync();
    }

    public EmailNotification? TryTakeEmail(string recipient, string? reference = null)
    {
        while (EmailQueue.TryRead(out var notification))
        {
            if (notification.ToEmail == recipient
                && (reference is null || notification.Subject.Contains(reference, StringComparison.Ordinal)))
                return notification;
        }
        return null;
    }

    public SmsNotification? TryTakeSms(string recipient, string? reference = null)
    {
        while (SmsQueue.TryRead(out var notification))
        {
            if (notification.ToPhone == recipient
                && (reference is null || notification.Message.Contains(reference, StringComparison.Ordinal)))
                return notification;
        }
        return null;
    }

    public async Task<AdminUser?> FindAdminAsync(Guid id)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductStoreContext>();
        return await db.AdminUsers.AsNoTracking().FirstOrDefaultAsync(user => user.Id == id);
    }

    public async Task<productStore.Api.Models.Command?> FindOrderAsync(Guid id)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductStoreContext>();
        return await db.Commands.AsNoTracking().FirstOrDefaultAsync(command => command.Id == id);
    }

    public async Task<List<productStore.Api.Models.BackupReport>> BackupReportsAsync()
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductStoreContext>();
        return await db.BackupReports.AsNoTracking().OrderByDescending(item => item.OnDate).ToListAsync();
    }

    public async Task<Guid> AddOrderAsync(Guid adminId, decimal total, string status, decimal paidAmount)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductStoreContext>();
        var command = Command(Guid.NewGuid(), $"BS-{Guid.NewGuid():N}"[..14], adminId, total, status,
            adminId == OwnerId ? 0m : 500m);
        var admin = await db.AdminUsers.AsNoTracking().SingleOrDefaultAsync(user => user.Id == adminId);
        command.CreatedByAdminName = admin?.Username;
        command.CreatedByAdminRole = admin?.Role;
        command.CreatedByAdminPhone = admin?.Phone;
        command.CommissionPaidAmount = paidAmount;
        command.CommissionPaidAt = paidAmount > 0 ? DateTime.UtcNow : null;
        db.Commands.Add(command);
        await db.SaveChangesAsync();
        return command.Id;
    }

    public async Task RemoveOrderAsync(Guid orderId)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductStoreContext>();
        var command = await db.Commands.FindAsync(orderId);
        if (command is not null) db.Commands.Remove(command);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        if (app is not null) await app.DisposeAsync();
        if (connection is not null) await connection.DisposeAsync();
        if (!string.IsNullOrEmpty(contentRoot) && Directory.Exists(contentRoot))
            Directory.Delete(contentRoot, true);
    }

    public static SaveCommand OrderSave(decimal total, decimal? commissionAmount = null, int quantity = 1, decimal? depositAmount = null, string? customizeName = null) => new(
        CustomerId,
        ProductId,
        GenreId,
        ColorId,
        SizeId,
        "Douala",
        new DateOnly(2026, 11, 28),
        total,
        null,
        "/uploads/test.jpg",
        depositAmount ?? Math.Ceiling(12500m * quantity * 0.40m),
        CommissionAmount: commissionAmount,
        Quantity: quantity,
        CustomizeName: customizeName);

    private static productStore.Api.Models.Command Command(Guid id, string reference, Guid adminId, decimal total, string status,
        decimal commission) => new()
    {
        Id = id,
        ReferenceNumber = reference,
        CustomerId = CustomerId,
        CreatedByAdminId = adminId,
        CreatedByAdminName = adminId == OwnerId ? "owner" : adminId == ViewerId ? "staff-one" : "staff-two",
        CreatedByAdminRole = adminId == OwnerId ? "Owner" : "Viewer",
        CreatedByAdminPhone = adminId == ViewerId ? "+237650111222" : adminId == OtherViewerId ? "+237650333444" : null,
        ProductId = ProductId,
        Model = "Golden Bracelet",
        GenreId = GenreId,
        ColorId = ColorId,
        SizeId = SizeId,
        DeliveryAddress = "Douala",
        Date = new DateOnly(2026, 11, 28),
        Total = total,
        Status = status,
        CommissionAmount = commission
    };

    private static string FindFrontendFile(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "MaisonChain-app", "charm-store", "dist",
                "charm-store", "browser", name);
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Build the Angular application before running integration tests. Missing {name}.");
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].ToString();
            var id = Request.Headers["X-Test-Id"].ToString();
            if (string.IsNullOrWhiteSpace(role) || !Guid.TryParse(id, out _))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, id),
                new Claim(ClaimTypes.Role, role)
            };
            var identity = new ClaimsIdentity(claims, "Test");
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "Test");
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}

/// Captures what an IEmailSender was asked to deliver, so a test can inspect the .docx attachment without a network.
public sealed class RecordingEmailSender : IEmailSender
{
    public sealed record Sent(string ToEmail, string ToName, string Subject, string HtmlBody, EmailAttachment? Attachment);

    private readonly System.Collections.Concurrent.ConcurrentQueue<Sent> items = new();

    public IReadOnlyCollection<Sent> All => items.ToArray();

    public Task<bool> SendAsync(string toEmail, string toName, string subject, string htmlBody,
        CancellationToken cancellationToken = default, EmailAttachment? attachment = null)
    {
        items.Enqueue(new Sent(toEmail, toName, subject, htmlBody, attachment));
        return Task.FromResult(true);
    }
}
