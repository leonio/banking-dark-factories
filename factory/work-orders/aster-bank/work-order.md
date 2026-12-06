# Work order: aster-bank

**Bank:** Aster Bank, Netherlands · **Export:** "Download transactions (CSV)" in the web app · **From:** onboarding analyst

Customers upload Aster Bank's CSV export to bring their transactions into the app. Build an import profile for it.

What we know:

- One row per transaction. The first line is the header.
- `Amount` is signed: negative is money out.
- `Balance` is the running balance after each transaction. We do not import it.
- Descriptions can contain commas; the bank puts those in double quotes.

Two sample exports are attached, each with the statement it must import as.
