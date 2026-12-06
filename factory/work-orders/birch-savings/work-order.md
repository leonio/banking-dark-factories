# Work order: birch-savings

**Bank:** Birch Savings, Germany · **Export:** "Umsätze exportieren (CSV)" in online banking · **From:** onboarding analyst

Customers upload Birch Savings' CSV export. Build an import profile for it.

What we know:

- Three lines of account details come before the header.
- Money out is in `Soll`, money in is in `Haben`; exactly one of the two is filled on each row.
- Amounts and dates are written the German way.
- `Valuta` is the value date and `Saldo` the running balance. We import neither.
- Descriptions can contain semicolons; the bank puts those in double quotes.

Two sample exports are attached, each with the statement it must import as.
