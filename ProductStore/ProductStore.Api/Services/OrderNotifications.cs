using System.Globalization;
using System.Net;
using productStore.Api.Models;

namespace ProductStore.Api.Services;

public sealed record NotificationResult(bool EmailQueued, bool SmsQueued);

public sealed class OrderNotifications(
    EmailNotificationQueue emailQueue,
    SmsNotificationQueue smsQueue,
    IConfiguration config)
{
    internal const string DefaultAdminEmail = "mouayadmohamed8@gmail.com";

    public NotificationResult QueueOrderCreated(
        Command order,
        Customer customer,
        string? paymentInstructions)
    {
        QueueAdminOrderCreated(order, customer);
        return Queue(
            order,
            customer,
            "Commande reçue",
            "Nous avons bien reçu votre commande. Versez l’acompte pour lancer le traitement.",
            string.IsNullOrWhiteSpace(paymentInstructions) ? null : $"<h3>Comment payer</h3><p>{WebUtility.HtmlEncode(paymentInstructions)}</p>");
    }

    public NotificationResult QueuePaymentSubmitted(Command order, Customer customer) =>
        Queue(
            order,
            customer,
            "Paiement reçu, vérification en cours",
            "Nous avons reçu votre identifiant de transaction et confirmerons le paiement après vérification.");

    public NotificationResult QueuePaymentConfirmed(
        Command order,
        Customer customer,
        string headline) =>
        Queue(
            order,
            customer,
            headline,
            headline == "Paiement complet"
                ? "Votre paiement est complet. Merci."
                : "Votre acompte est confirmé. Nous pouvons maintenant traiter votre commande.");

    public bool QueueCommissionPaid(Command order, string? adminName, string? adminPhone)
    {
        var phone = PhoneNumber.Normalize(adminPhone);
        if (!SmsSettings.IsEnabled(config) || phone is null) return false;

        var lines = new List<string>
        {
            "Beauty and Shine By Moucris",
            "Commission payée",
            $"Bonjour {adminName},",
            $"Réf. : {order.ReferenceNumber}",
            $"Commission : {Money(order.CommissionPaidAmount)}"
        };
        if (!string.IsNullOrWhiteSpace(order.CommissionPaymentNote))
            lines.Add($"Note : {Compact(order.CommissionPaymentNote, 120)}");
        lines.Add("Merci.");
        return smsQueue.TryEnqueue(new SmsNotification(phone, string.Join("\n", lines)));
    }

    private void QueueAdminOrderCreated(Command order, Customer customer)
    {
        var configuredAddress = config["Notifications:AdminEmail"];
        var adminAddress = string.IsNullOrWhiteSpace(configuredAddress)
            ? DefaultAdminEmail
            : configuredAddress.Trim();
        if (!EmailAddress.TryNormalize(adminAddress, out var adminEmail) || adminEmail.Length == 0) return;

        emailQueue.TryEnqueue(new EmailNotification(
            adminEmail,
            "Beauty and Shine By Moucris",
            $"Nouvelle commande {order.ReferenceNumber} - {order.Model}",
            BuildAdminNewOrderEmail(order, customer)));
    }

    private static string BuildAdminNewOrderEmail(Command order, Customer customer)
    {
        string E(string? value) => WebUtility.HtmlEncode(value ?? "");
        string Row(string label, string value) =>
            $"<tr><td style=\"padding:6px 0;border-bottom:1px solid #ebe0ec\">{label}</td><td style=\"padding:6px 0;border-bottom:1px solid #ebe0ec;text-align:right\">{value}</td></tr>";
        var paymentReference = string.IsNullOrWhiteSpace(order.PaymentReference)
            ? ""
            : Row("Identifiant de transaction", E(order.PaymentReference));
        var note = string.IsNullOrWhiteSpace(order.Note)
            ? ""
            : $"<p><strong>Note de commande :</strong> {E(order.Note)}</p>";

        return $"""
        <div lang="fr" style="font-family:Arial,Helvetica,sans-serif;max-width:560px;margin:auto;color:#2a1f2d;line-height:1.5">
          <h2 style="color:#7d4e7e">Nouvelle commande {E(order.ReferenceNumber)}</h2>
          <table style="width:100%;border-collapse:collapse">
            {Row("Client", E(customer.FullName))}
            {Row("Téléphone", E(customer.Phone))}
            {Row("E-mail", E(customer.Email))}
            {Row("Articles", E(order.Model))}
            {Row("Total", Money(order.Total))}
            {Row("Acompte à verser", Money(order.DepositAmount))}
            {Row("Solde", Money(Balance(order)))}
            {Row("Statut", E(StatusLabel(order.Status)))}
            {Row("Paiement", E(PaymentLabel(order.PaymentStatus)))}
            {Row("Moyen de paiement", E(order.PaymentMethod))}
            {Row("Saisie par", E(string.IsNullOrWhiteSpace(order.CreatedByAdminName) ? "Boutique en ligne" : order.CreatedByAdminName))}
            {paymentReference}
            {Row("Adresse de livraison", E(order.DeliveryAddress))}
          </table>
          {note}
          <p style="color:#75677a;font-size:13px;margin-top:24px">Beauty and Shine By Moucris · Notification de commande pour l’administration.</p>
          <p>Ouvrez la page Commandes de votre tableau de bord d’administration pour assurer le suivi de cette commande.</p>
        </div>
        """;
    }

    public NotificationResult QueueStatusChanged(
        Command order,
        Customer customer,
        string previousStatus) =>
        order.Status == "Delivered"
            ? Queue(
                order,
                customer,
                "Commande livrée",
                $"Votre commande est passée du statut {StatusLabel(previousStatus)} à Livrée. Merci d’avoir acheté chez Beauty and Shine By Moucris.")
            : Queue(
                order,
                customer,
                $"Mise à jour de commande : {StatusLabel(order.Status)}",
                $"Le statut de votre commande est passé de {StatusLabel(previousStatus)} à {StatusLabel(order.Status)}.");

    private NotificationResult Queue(
        Command order,
        Customer customer,
        string headline,
        string introduction,
        string? extraHtml = null)
    {
        var emailQueued = EmailAddress.TryNormalize(customer.Email, out var email)
            && email.Length > 0
            && emailQueue.TryEnqueue(new EmailNotification(
                email,
                customer.FullName,
                $"{headline} - {order.ReferenceNumber}",
                BuildEmail(order, customer, headline, introduction, extraHtml)));

        var normalizedPhone = PhoneNumber.Normalize(customer.Phone);
        var smsQueued = customer.SmsUpdates
            && SmsSettings.IsEnabled(config)
            && normalizedPhone is not null
            && smsQueue.TryEnqueue(new SmsNotification(
                normalizedPhone,
                BuildSms(order, headline)));

        return new NotificationResult(emailQueued, smsQueued);
    }

    private static string BuildEmail(
        Command order,
        Customer customer,
        string headline,
        string introduction,
        string? extraHtml)
    {
        string E(string? value) => WebUtility.HtmlEncode(value ?? "");
        var tracking = string.IsNullOrWhiteSpace(order.TrackingNumber)
            ? ""
            : $"<tr><td style=\"padding:6px 0;border-bottom:1px solid #ebe0ec\">Numéro de suivi</td><td style=\"padding:6px 0;border-bottom:1px solid #ebe0ec;text-align:right\"><strong>{E(order.TrackingNumber)}</strong></td></tr>";
        var note = string.IsNullOrWhiteSpace(order.StatusNote)
            ? ""
            : $"<p><strong>Dernière mise à jour :</strong> {E(LocalizeStatusNote(order.StatusNote))}</p>";
        var paymentReference = string.IsNullOrWhiteSpace(order.PaymentReference)
            ? ""
            : $"<tr><td style=\"padding:6px 0;border-bottom:1px solid #ebe0ec\">Identifiant de transaction</td><td style=\"padding:6px 0;border-bottom:1px solid #ebe0ec;text-align:right\">{E(order.PaymentReference)}</td></tr>";

        return $"""
        <div lang="fr" style="font-family:Arial,Helvetica,sans-serif;max-width:560px;margin:auto;color:#2a1f2d;line-height:1.5">
          <h2 style="color:#7d4e7e;margin-bottom:4px">{E(headline)}</h2>
          <p>Bonjour {E(customer.FullName)},</p>
          <p>{E(introduction)}</p>
          <p>La référence de votre commande est <strong>{E(order.ReferenceNumber)}</strong>.</p>
          <table style="width:100%;border-collapse:collapse">
            <tr><td style="padding:6px 0;border-bottom:1px solid #ebe0ec">Statut de la commande</td><td style="padding:6px 0;border-bottom:1px solid #ebe0ec;text-align:right"><strong>{E(StatusLabel(order.Status))}</strong></td></tr>
            <tr><td style="padding:6px 0;border-bottom:1px solid #ebe0ec">Statut du paiement</td><td style="padding:6px 0;border-bottom:1px solid #ebe0ec;text-align:right"><strong>{E(PaymentLabel(order.PaymentStatus))}</strong></td></tr>
            <tr><td style="padding:6px 0;border-bottom:1px solid #ebe0ec">Articles</td><td style="padding:6px 0;border-bottom:1px solid #ebe0ec;text-align:right">{E(order.Model)}</td></tr>
            <tr><td style="padding:6px 0;border-bottom:1px solid #ebe0ec">Total</td><td style="padding:6px 0;border-bottom:1px solid #ebe0ec;text-align:right">{Money(order.Total)}</td></tr>
            <tr><td style="padding:6px 0;border-bottom:1px solid #ebe0ec">Acompte</td><td style="padding:6px 0;border-bottom:1px solid #ebe0ec;text-align:right">{Money(order.DepositAmount)}</td></tr>
            <tr><td style="padding:6px 0;border-bottom:1px solid #ebe0ec">Solde</td><td style="padding:6px 0;border-bottom:1px solid #ebe0ec;text-align:right">{Money(Balance(order))}</td></tr>
            <tr><td style="padding:6px 0;border-bottom:1px solid #ebe0ec">Moyen de paiement</td><td style="padding:6px 0;border-bottom:1px solid #ebe0ec;text-align:right">{E(order.PaymentMethod)}</td></tr>
            {paymentReference}
            {tracking}
            <tr><td style="padding:6px 0">Adresse de livraison</td><td style="padding:6px 0;text-align:right">{E(order.DeliveryAddress)}</td></tr>
          </table>
          {note}
          {extraHtml}
          <p style="color:#75677a;font-size:13px;margin-top:24px">Conservez cet e-mail et votre référence pour le suivi. Beauty and Shine By Moucris.</p>
        </div>
        """;
    }

    private static string BuildSms(Command order, string headline)
    {
        var lines = new List<string>
        {
            "Beauty and Shine By Moucris",
            headline,
            $"Réf. : {order.ReferenceNumber}",
            $"Statut : {StatusLabel(order.Status)} | Paiement : {PaymentLabel(order.PaymentStatus)}",
            $"Articles : {Compact(order.Model, 120)}",
            $"Total : {Money(order.Total)} | Acompte : {Money(order.DepositAmount)} | Solde : {Money(Balance(order))}"
        };

        if (!string.IsNullOrWhiteSpace(order.TrackingNumber))
            lines.Add($"Suivi : {Compact(order.TrackingNumber, 100)}");
        if (!string.IsNullOrWhiteSpace(order.PaymentReference))
            lines.Add($"Transaction : {Compact(order.PaymentReference, 100)}");
        if (!string.IsNullOrWhiteSpace(order.StatusNote))
            lines.Add($"Mise à jour : {Compact(LocalizeStatusNote(order.StatusNote), 120)}");

        lines.Add("Conservez cette référence pour le suivi.");
        return string.Join("\n", lines);
    }

    internal static string StatusLabel(string? status) => status switch
    {
        "Pending" => "En attente",
        "Processing" => "En traitement",
        "Shipped" => "Expédiée",
        "Delivered" => "Livrée",
        "Cancelled" => "Annulée",
        _ => status ?? ""
    };

    private static string PaymentLabel(string? status) => status switch
    {
        "Unpaid" => "Non payée",
        "Payment submitted" => "Paiement soumis",
        "Deposit paid" => "Acompte payé",
        "Paid in full" => "Payée en totalité",
        _ => status ?? ""
    };

    private static string LocalizeStatusNote(string? note)
    {
        const string prefix = "Status changed from ";
        if (note is null || !note.StartsWith(prefix, StringComparison.Ordinal) || !note.EndsWith('.')) return note ?? "";
        var statuses = note[prefix.Length..^1].Split(" to ");
        return statuses.Length == 2
            ? $"Statut modifié : {StatusLabel(statuses[0])} → {StatusLabel(statuses[1])}."
            : note;
    }

    private static decimal Balance(Command order) =>
        order.PaymentStatus == "Paid in full" ? 0 : Math.Max(0, order.Total - order.DepositAmount);

    private static string Money(decimal value) =>
        value.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ') + " KMF";

    private static string Compact(string? value, int maxLength)
    {
        var text = string.Join(" ", (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= maxLength ? text : text[..maxLength].TrimEnd() + "…";
    }
}
