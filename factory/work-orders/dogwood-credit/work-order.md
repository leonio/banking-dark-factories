# Work order: dogwood-credit

**Bank:** Dogwood Credit, United Kingdom · **Export:** "Download statement (tab-separated)" · **From:** onboarding analyst

Customers upload Dogwood Credit's statement export. Build an import profile for it.

What we know:

- Tab-separated, with a header line.
- Money out is in `Paid out`, money in is in `Paid in`.
- Every export starts with a `BALANCE BROUGHT FORWARD` line. It is not a transaction.
- `Balance` is the running balance. We do not import it.

Two sample exports are attached, from April and May, each with the statement it must import as.
