// Opens an address in the real Chrome of this computer. Usage: node https-check.mjs <address> <refused|opens>
import { chromium } from 'playwright-core';
const [url, want] = process.argv.slice(2);
const browser = await chromium.launch({ channel: 'chrome' }), page = await browser.newPage();
let got;
try { await page.goto(url); await page.waitForSelector('text=First setup'); got = 'opens'; }
catch (e) { got = e.message.includes('ERR_CERT_AUTHORITY_INVALID') ? 'refused' : e.message; }
await browser.close();
console.log(`${url}: ${got}`);
if (got !== want) process.exit(1);
