const { app } = require('@azure/functions');
const { timingSafeEqual } = require('node:crypto');
const nodemailer = require('nodemailer');

async function otp(request) {
  const key = Buffer.from(process.env.RC_RELAY_KEY || '');
  const input = Buffer.from(request.headers.get('x-relay-key') || '');
  if (key.length < 40 || key.length !== input.length || !timingSafeEqual(key, input)) {
    return { status: 401 };
  }

  const body = await request.json().catch(() => null);
  const probe = body?.kind === 'check';
  const { to, kind, code } = body || {};
  if (!probe && (typeof to !== 'string' || to.length > 254 ||
      !/^[^\s<>,;:@"]+@[^\s<>,;:@"]+\.[^\s<>,;:@"]+$/u.test(to) ||
      typeof code !== 'string' || !/^[0-9]{6}$/.test(code) ||
      !['verify', 'reset'].includes(kind))) return { status: 400 };

  const user = process.env.RC_SMTP_USER;
  const pass = process.env.RC_SMTP_PASSWORD;
  if (!user || !pass) return { status: 503 };
  const transport = nodemailer.createTransport({
    host: 'smtp.gmail.com', port: 587, secure: false, requireTLS: true,
    connectionTimeout: 8000, greetingTimeout: 8000, socketTimeout: 12000,
    auth: { user, pass }, disableFileAccess: true, disableUrlAccess: true
  });
  try {
    if (probe) await transport.verify();
    else {
      const purpose = kind === 'verify' ? 'xác nhận email' : 'đặt lại mật khẩu';
      await transport.sendMail({
        from: { name: 'ReliefConnect', address: user }, to: { address: to },
        subject: 'ReliefConnect — Mã ' + purpose,
        text: 'Mã ' + purpose + ' của bạn là ' + code +
          '. Mã có hiệu lực trong 15 phút. Nếu bạn không yêu cầu, hãy bỏ qua email này.'
      });
    }
    return { status: 204 };
  } catch {
    return { status: 502 };
  } finally {
    transport.close();
  }
}

app.http('otp', { methods: ['POST'], authLevel: 'anonymous', handler: otp });
