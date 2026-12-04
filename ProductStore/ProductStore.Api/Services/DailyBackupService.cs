using System.Globalization;
using Microsoft.EntityFrameworkCore;
using productStore.Api.Data;
using ProductStore.Api.Models;

namespace ProductStore.Api.Services;

public sealed class DailyBackupService(
    ProductStoreContext db,
    IConfiguration config,
    IEmailSender sender,
    ILogger<DailyBackupService> logger)
{
    public const string DefaultRecipient = "mouayadmohamed8@gmail.com";
    private const string WordContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private const string FileNamePrefix = "sauvegarde-beauty-shine";

    /// The owner address: the backup key wins, then the notification address, then the hard-coded owner.
    public static string Recipient(IConfiguration config)
    {
        var address = EmailAddress.Normalize(config["Backup:EmailTo"]);
        if (address.Length == 0) address = EmailAddress.Normalize(config["Notifications:AdminEmail"]);
        return address.Length > 0 ? address : DefaultRecipient;
    }

    /// The hour of the daily run in UTC. 13:00 UTC is 15:00 in Egypt and 16:00 in the Comoros.
    public static int HourUtc(IConfiguration config) => Math.Clamp(config.GetValue("Backup:HourUtc", 13), 0, 23);

    /// A second mailbox that receives the same file, used to show the owner a sample without changing the daily recipient.
    public static string CopyRecipient(IConfiguration config) => EmailAddress.Normalize(config["Backup:CopyTo"]);

    /// The daily recipient keeps the tracked report; extra addresses receive the same file as copies.
    public async Task<productStore.Api.Models.BackupReport> RunAsync(DateOnly today, CancellationToken ct, string? copyTo = null)
    {
        var recipient = Recipient(config);
        var copies = new[] { copyTo, CopyRecipient(config) }
            .Select(EmailAddress.Normalize)
            .Where(address => address.Length > 0 && address != recipient)
            .Distinct()
            .ToList();
        var report = await db.BackupReports.SingleOrDefaultAsync(item => item.OnDate == today, ct);
        var isNew = report is null;
        report = isNew ? new productStore.Api.Models.BackupReport { OnDate = today, Recipient = recipient } : report!;
        report.Attempts++;
        report.Recipient = recipient;
        try
        {
            var sections = await SectionsAsync(ct);
            var rows = sections.Sum(section => section.Rows.Count);
            var fileName = $"{FileNamePrefix}-{today:yyyy-MM-dd}.docx";
            var bytes = WordDocument.Build(
                "Beauty and Shine By Moucris – Sauvegarde quotidienne",
                $"Situation complète enregistrée le {today:dd/MM/yyyy}. Généré automatiquement pour la conservation des commandes, clients et produits.",
                sections);
            var sent = await sender.SendAsync(recipient, "Beauty and Shine By Moucris",
                $"Sauvegarde Beauty and Shine – {today:dd/MM/yyyy}", Body(today, rows, bytes.Length, fileName), ct,
                new EmailAttachment(fileName, WordContentType, bytes));
            if (!sent) throw new InvalidOperationException("Aucun expéditeur d'e-mail n'a accepté le message ; vérifiez la configuration d'e-mail.");
            foreach (var address in copies)
            {
                // A copy must never mark the daily backup as failed, otherwise the owner receives it twice on retry.
                try { await sender.SendAsync(address, "Beauty and Shine By Moucris",
                    $"Copie de sauvegarde Beauty and Shine – {today:dd/MM/yyyy}", Body(today, rows, bytes.Length, fileName), ct,
                    new EmailAttachment(fileName, WordContentType, bytes)); }
                catch (Exception copyError) { logger.LogWarning(copyError, "Backup copy for {Date} to {Address} failed.", today, address); }
            }
            report.Status = "Sent";
            report.SentAt = DateTime.UtcNow;
            report.FileName = fileName;
            report.Rows = rows;
            report.Bytes = bytes.Length;
            report.LastError = "";
        }
        catch (Exception error)
        {
            report.Status = "Failed";
            report.LastError = error.Message[..Math.Min(error.Message.Length, 1500)];
            logger.LogWarning(error, "Daily backup for {Date} failed on attempt {Attempt}.", today, report.Attempts);
        }
        if (isNew) db.BackupReports.Add(report);
        await db.SaveChangesAsync(ct);
        return report;
    }

    private static string Body(DateOnly today, int rows, int bytes, string fileName)
    {
        var kilo = bytes / 1024 + (bytes % 1024 > 0 ? 1 : 0);
        return $"""
        <div lang="fr" style="font-family:Arial,Helvetica,sans-serif;max-width:620px;margin:auto;color:#21182d;line-height:1.55">
          <h2 style="color:#7c3aed">Sauvegarde quotidienne Beauty and Shine By Moucris</h2>
          <p>Bonjour,</p>
          <p>La sauvegarde du <strong>{today:dd/MM/yyyy}</strong> est jointe à ce message au format Word.</p>
          <table style="width:100%;border-collapse:collapse">
            <tr><td style="padding:8px 0;border-bottom:1px solid #eee">Date des données</td><td style="padding:8px 0;border-bottom:1px solid #eee;text-align:right"><strong>{today:dd/MM/yyyy}</strong></td></tr>
            <tr><td style="padding:8px 0;border-bottom:1px solid #eee">Lignes enregistrées</td><td style="padding:8px 0;border-bottom:1px solid #eee;text-align:right"><strong>{rows}</strong></td></tr>
            <tr><td style="padding:8px 0;border-bottom:1px solid #eee">Fichier</td><td style="padding:8px 0;border-bottom:1px solid #eee;text-align:right"><strong>{fileName}</strong></td></tr>
            <tr><td style="padding:8px 0;border-bottom:1px solid #eee">Taille</td><td style="padding:8px 0;border-bottom:1px solid #eee;text-align:right"><strong>{kilo} Ko</strong></td></tr>
          </table>
          <p>Le document contient les tableaux de synthèse, commandes, clients, produits et administrateurs. Les mots de passe ne sont jamais inclus dans la sauvegarde.</p>
          <p style="color:#75667f">Beauty and Shine By Moucris · Sauvegarde automatique</p>
        </div>
        """;
    }

    private async Task<List<WordSection>> SectionsAsync(CancellationToken ct)
    {
        var customers = await db.Customers.AsNoTracking().ToListAsync(ct);
        var products = await db.Products.AsNoTracking().ToListAsync(ct);
        var commands = await db.Commands.AsNoTracking().ToListAsync(ct);
        var genres = await db.Genres.AsNoTracking().ToListAsync(ct);
        var colors = await db.Colors.AsNoTracking().ToListAsync(ct);
        var sizes = await db.Sizes.AsNoTracking().ToListAsync(ct);
        var admins = await db.AdminUsers.AsNoTracking().ToListAsync(ct);
        var imageCount = await db.StoredImages.AsNoTracking().CountAsync(ct);

        // The order entity declares no navigation properties, so every name is joined manually by Guid.
        var customerName = customers.ToDictionary(c => c.Id, c => c);
        var genreName = genres.ToDictionary(g => g.Id, g => g.Name);
        var colorName = colors.ToDictionary(c => c.Id, c => c.Name);
        var sizeName = sizes.ToDictionary(s => s.Id, s => s.Name);

        var ordersPerCustomer = commands.GroupBy(c => c.CustomerId)
            .ToDictionary(g => g.Key, g => g.Count());

        var open = commands.Where(c => c.Status != "Cancelled").ToList();
        var collected = open.Sum(c => c.PaymentStatus switch
        {
            "Paid in full" => c.Total,
            "Deposit paid" or "Payment submitted" => c.DepositAmount,
            _ => 0m
        });

        var sections = new List<WordSection>
        {
            new("Synthèse", "Totaux calculés à partir de la base de données au moment de l'envoi.",
                ["Indicateur", "Valeur"],
                [
                    new[] { "Clients", customers.Count.ToString() },
                    new[] { "Produits", products.Count.ToString() },
                    new[] { "Commandes", commands.Count.ToString() },
                    new[] { "Commandes livrées", commands.Count(c => c.Status == "Delivered").ToString() },
                    new[] { "Commandes en attente", commands.Count(c => c.Status == "Pending").ToString() },
                    new[] { "Commandes expédiées", commands.Count(c => c.Status == "Shipped").ToString() },
                    new[] { "Commandes annulées", commands.Count(c => c.Status == "Cancelled").ToString() },
                    new[] { "Chiffre d'affaires (hors annulées)", Money(open.Sum(c => c.Total)) },
                    new[] { "Total encaissé", Money(collected) },
                    new[] { "Non payées", commands.Count(c => c.PaymentStatus == "Unpaid").ToString() },
                    new[] { "Paiements soumis", commands.Count(c => c.PaymentStatus == "Payment submitted").ToString() },
                    new[] { "Acomptes payés", commands.Count(c => c.PaymentStatus == "Deposit paid").ToString() },
                    new[] { "Payées en totalité", commands.Count(c => c.PaymentStatus == "Paid in full").ToString() },
                    new[] { "Commission à verser", Money(open.Sum(c => c.CommissionAmount)) },
                    new[] { "Commission versée", Money(commands.Sum(c => c.CommissionPaidAmount)) },
                    new[] { "Images stockées", imageCount.ToString() },
                    new[] { "Administrateurs", admins.Count.ToString() }
                ])
        };

        sections.Add(new WordSection("Commandes", "Une commande par ligne, de la plus récente à la plus ancienne.",
            ["Référence", "Client", "Téléphone client", "Modèle", "Quantité", "Total", "Date", "Statut", "Statut paiement", "Suivi", "Adresse"],
            commands.OrderByDescending(c => c.Date).ThenByDescending(c => c.CreatedAt).Select(c => new[]
            {
                c.ReferenceNumber,
                customerName.TryGetValue(c.CustomerId, out var customer) ? customer.FullName : "-",
                customerName.TryGetValue(c.CustomerId, out var phoneOwner) ? phoneOwner.Phone ?? "-" : "-",
                c.Model,
                c.Quantity.ToString(),
                Money(c.Total),
                c.Date.ToString("dd/MM/yyyy"),
                StatusLabel(c.Status),
                PaymentLabel(c.PaymentStatus),
                c.TrackingNumber ?? "-",
                c.DeliveryAddress
            }).ToList()));

        sections.Add(new WordSection("Clients", "Fiches clients et activité associée, de la dernière visite la plus récente.",
            ["Référence / Nom", "Téléphone", "E-mail", "Ville / Adresse", "Mises à jour SMS", "Dernière visite", "Nombre de commandes"],
            customers.OrderByDescending(c => c.LastVisit ?? DateTime.MinValue).ThenBy(c => c.FullName).Select(c => new[]
            {
                c.FullName,
                c.Phone ?? "-",
                c.Email,
                c.Address ?? "-",
                c.SmsUpdates ? "Oui" : "Non",
                c.LastVisit?.ToString("dd/MM/yyyy") ?? "-",
                ordersPerCustomer.TryGetValue(c.Id, out var count) ? count.ToString() : "0"
            }).ToList()));

        sections.Add(new WordSection("Produits", "Catalogue produits, de la nouveauté à l'ancien.",
            ["Modèle", "Genre", "Couleur", "Taille", "Prix", "Date de sortie", "URL image"],
            products.OrderByDescending(p => p.ReleaseDate).ThenBy(p => p.Model).Select(p => new[]
            {
                p.Model,
                genreName.TryGetValue(p.GenreId, out var genre) ? genre : "-",
                colorName.TryGetValue(p.ColorId, out var color) ? color : "-",
                sizeName.TryGetValue(p.SizeId, out var size) ? size : "-",
                Money(p.Price),
                p.ReleaseDate.ToString("dd/MM/yyyy"),
                p.ImageUrl ?? "-"
            }).ToList()));

        sections.Add(new WordSection("Administrateurs",
            "Comptes administrateurs. Le mot de passe n'est jamais exporté.",
            ["Identifiant", "Rôle", "Téléphone", "Créé le"],
            admins.OrderByDescending(a => a.CreatedAt).ThenBy(a => a.Username).Select(a => new[]
            {
                a.Username, a.Role, a.Phone ?? "-", a.CreatedAt.ToString("dd/MM/yyyy")
            }).ToList()));

        return sections;
    }

    private static string StatusLabel(string status) => status switch
    {
        "Pending" => "En attente",
        "Processing" => "En traitement",
        "Shipped" => "Expédiée",
        "Delivered" => "Livrée",
        "Cancelled" => "Annulée",
        _ => status
    };

    private static string PaymentLabel(string status) => status switch
    {
        "Unpaid" => "Non payée",
        "Payment submitted" => "Paiement soumis",
        "Deposit paid" => "Acompte payé",
        "Paid in full" => "Payée en totalité",
        _ => status
    };

    private static string Money(decimal value) =>
        value.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ') + " KMF";
}
