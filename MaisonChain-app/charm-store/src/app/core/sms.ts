/// The same message as the SMS link, opened in WhatsApp instead: no filter can put it in spam.
export function whatsapp(link: string | null): string | null {
  if (!link) return null;
  const [number, query] = link.replace(/^sms:/, '').split('?');
  const digits = number.replace(/\D/g, '');
  if (digits.length < 8) return null;
  return `https://wa.me/${digits}?text=${encodeURIComponent(new URLSearchParams(query ?? '').get('body') ?? '')}`;
}
