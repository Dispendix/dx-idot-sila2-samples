# SiLA 2 Certificates and SSL for the I.DOT

This guide explains how the I.DOT SiLA 2 server creates its certificates, how to connect without certificate checks (what customers usually call "turning off SSL"), and what can go wrong.

## Which part do I need?

| I am… | Read |
|---|---|
| Customer IT on a closed / offline network and want to "turn off SSL" | [1. Turn off SSL checks in a closed network](#1-turn-off-ssl-checks-in-a-closed-network) |
| Managing the I.DOT PC (backups, reinstalls, resets) | [2. How the server creates its certificates](#2-how-the-server-creates-its-certificates) |
| A developer writing or changing a SiLA 2 client | [3. Certificate settings in the C# sample](#3-certificate-settings-in-the-c-sample) |
| Dealing with a connection problem | [4. Potential issues and troubleshooting](#4-potential-issues-and-troubleshooting) |

## Five facts to know first

1. **SiLA 2 always uses encryption (TLS, sometimes still called SSL).** Every connection is `https://`.
2. **The I.DOT server makes its own certificates** on its first start. Nobody has to create, buy, or install them.
3. **No internet is needed.** Nothing is checked online.
4. **"Turning off SSL" means turning off the certificate check on the client.** The traffic stays encrypted, but the client no longer checks *who* it's talking to.
5. **A fully unencrypted (`http://`) connection isn't a setting.** You don't need one anyway; see [1.4](#14-can-ssl-be-turned-off-completely).

---

## 1. Turn off SSL checks in a closed network

*For customer IT. No programming needed.*

A request we often get from labs on isolated networks: *"We have no internet. Please turn off the certificates / SSL so our system can just connect."*

### 1.1 Short answer

Nothing needs to change on the I.DOT, and no internet is needed. **Set your SiLA 2 client to skip the server certificate check.** After that, no certificate has to be installed, copied, renewed, or trusted anywhere.

### 1.2 Steps

**Step 1: Client software.** In your SiLA 2 client (scheduler, LIMS, PMS, or custom code), turn off server certificate validation. The option goes by different names, for example:

- "Accept any server certificate" / "Accept untrusted certificates"
- "Skip certificate verification" / "Ignore SSL errors"
- "Allow self-signed certificates"

> **Careful with "insecure":** in some SiLA 2 client libraries, "insecure" means plain unencrypted `http://`, which the I.DOT doesn't accept. If an "insecure" mode can't connect, use the "accept any / self-signed certificate" option instead.

The C# sample in this repository already skips the check by default.

**Step 2: Firewall.** Open these ports:

| What for | Port | Direction |
|---|---|---|
| SiLA 2 connection | **TCP 13745** (default) | Client PC → I.DOT PC |
| Automatic discovery (optional) | **UDP 5353** (mDNS) | Both ways, local network only |

If discovery (multicast) isn't allowed, connect directly to the I.DOT PC's IP address instead. In the C# sample, set `Connection:FQHN` and `Connection:Port` in `appsettings.json`.

**Step 3: I.DOT PC.** Nothing to do. The server creates and manages its certificates itself.

### 1.3 Common questions

| Question | Answer |
|---|---|
| Do we need internet? | **No.** The certificates are created locally and contain no online addresses, so nothing is ever looked up. |
| Do we need to install a certificate on the client PC? | **No**, as long as the client skips the certificate check. |
| Do we need a certificate from our IT or PKI team? | **No.** |
| Will the certificate expire? | It's valid for about 100 years. With the check turned off, expiry doesn't matter anyway. |
| Is the traffic still encrypted? | **Yes.** Only the identity check is turned off. |

### 1.4 Can SSL be turned off completely?

**No, and you don't need to.**

- The SiLA2 software the I.DOT uses always runs with encryption, and SiLA 2 is designed that way.
- With the certificate check turned off, encryption causes **no extra work**: no internet, no certificate handling, no expiry management. Clients "just connect".

> **The one trade-off:** with the check off, a device on the same network that pretends to be the I.DOT PC could receive commands meant for it. On an isolated lab network this is usually acceptable. If your IT wants that protection, a developer can turn the check back on ([3.4](#34-option-b1-check-using-the-ca-from-discovery) / [3.5](#35-option-b2-check-using-a-copied-cacrt-file)). It also works fully offline.

---

## 2. How the server creates its certificates

*For whoever manages the I.DOT PC.*

### 2.1 The four certificate files

| File | What it is | Can it be shared? |
|---|---|---|
| `ca.crt` | The server's own **certificate authority (CA)**. It "vouches" for the server certificate. | ✅ Yes. Clients may get a copy. |
| `ca.key` | Secret key of the CA | ❌ **Never.** Keep it on the I.DOT PC only. |
| `server.crt` | The **server certificate**, signed by the CA. It's sent to every client when it connects. | ✅ Yes |
| `server.key` | Secret key of the server certificate | ❌ **Never.** |

- **Where:** by default, in the server's installation folder (next to the SiLA2 library files). The I.DOT installation may use a different folder.
- **Valid for:** about 100 years.
- **Unique per PC:** every I.DOT installation creates its own CA. That's why no PC trusts it automatically: a client either skips the check or is given a copy of `ca.crt`.

<details>
<summary>Technical details (for developers)</summary>

- All files are PEM text. Keys are PKCS#8 RSA keys and signatures use SHA-256.
- CA subject: `CN=Root`. Server certificate subject: `CN=SiLA2`, with the server UUID in extension `1.3.6.1.4.1.58583`.
- The server certificate is valid until the CA expires. Both are valid from one minute before they were created.
- The server announces `ca.crt` in its mDNS discovery record as TXT entries `ca0=…`, `ca1=…`, … so discovering clients can read it.
- Source: `SiLA2.Utils.Security.CertificateProvider` / `CertificateRepository` in SiLA2.Utils 7.5.4.

</details>

### 2.2 What happens when the server starts

```mermaid
flowchart TD
    S[Server starts] --> Q1{server.crt and<br/>server.key exist?}
    Q1 -- yes --> U[Use them]
    Q1 -- no --> Q2{ca.crt and<br/>ca.key exist?}
    Q2 -- no --> CA[Create a NEW CA<br/>save ca.crt + ca.key]
    Q2 -- yes --> SC
    CA --> SC[Create a new server certificate<br/>signed by the CA<br/>save server.crt + server.key]
    SC --> U
    U --> R[Accept encrypted connections<br/>and announce ca.crt on the network]
```

In short:

- **First start after installation:** all four files are created.
- **Every later start:** the existing files are reused. Nothing changes.
- **A file is missing:** only what's needed is recreated. A missing `ca.crt` **or** `ca.key` means a completely new CA.

### 2.3 Common tasks

Stop the I.DOT SiLA 2 server before changing any files, and always handle files **in pairs** (`server.crt` + `server.key`, `ca.crt` + `ca.key`).

| Task | Steps | Effect on clients |
|---|---|---|
| **Back up the certificates** | Copy all four files to a safe place. Treat the `.key` files like passwords. | — |
| **Keep the same certificates after a reinstall or PC swap** | Put the four backed-up files back **before** the server starts for the first time. | None |
| **New server certificate, same CA** (e.g. `server.key` may have leaked) | Delete `server.crt` and `server.key`, then start the server. | None |
| **Start completely fresh** (e.g. `ca.key` may have leaked) | Delete all four files, then start the server. | Clients that use a copied `ca.crt` ([3.5](#35-option-b2-check-using-a-copied-cacrt-file)) need the new copy. Everyone else: none. |
| **Check which CA a server has** | Run `certutil -dump ca.crt` on both PCs and compare the `Cert Hash(sha1)` lines. Works offline. | — |

---

## 3. Certificate settings in the C# sample

*For developers.*

### 3.1 How the sample connects today

All connection code is in `FindServerChannel()` in [`ClientSample.cs`](../ClientSample.cs):

```csharp
var clientSetup = new SiLA2.Client.Configurator(_configuration, new string[] { });
var serverMap = await clientSetup.SearchForServers();          // 1. look for servers via mDNS

var server = serverMap.Values.FirstOrDefault(x => x.ServerType == "IDot SiLA2 Server");
if (server != null)
{
    // 2a. Server found: connect, certificate check OFF
    serverChannel = await clientSetup.GetChannel(server.Address, server.Port,
                                                 acceptAnyServerCertificate: true);
}
else
{
    // 2b. Not found: use FQHN/Port from appsettings.json, certificate check OFF (3rd argument)
    serverChannel = await clientSetup.ServiceProvider.GetService<IGrpcChannelProvider>()
                                     ?.GetChannel(fqhn, port, true)!;
}
```

Both paths connect over `https://` **with the certificate check off**. The host and port for path 2b come from [`appsettings.json`](../appsettings.json):

```json
"Connection": {
  "FQHN": "localhost",            // host used when discovery finds nothing
  "Port": 13745,                  // port used when discovery finds nothing
  "ServerDiscovery": {
    "NIC": "",                    // network adapter to search on ("" = default)
    "ServiceName": "_sila._tcp"   // name the I.DOT announces itself under
  }
}
```

There's no certificate setting in `appsettings.json`. Certificate checking is chosen **in code** only.

### 3.2 Choose a mode

| Mode | Certificate check | Use when | Section |
|---|---|---|---|
| **A: Skip the check** | Off | Development, simulation, closed lab networks, troubleshooting. *Current sample behaviour.* | [3.3](#33-option-a-skip-the-check-current-behaviour) |
| **B1: CA from discovery** | On | Production on a trusted network where discovery works | [3.4](#34-option-b1-check-using-the-ca-from-discovery) |
| **B2: Copied `ca.crt`** | On | Production with a fixed IP or untrusted network, or when discovery is blocked | [3.5](#35-option-b2-check-using-a-copied-cacrt-file) |

### 3.3 Option A: Skip the check (current behaviour)

No changes needed. The sample already passes `acceptAnyServerCertificate: true`. Traffic is encrypted, but any machine answering on the server's address is accepted. Don't ship this to production unless the customer has accepted that risk.

### 3.4 Option B1: Check using the CA from discovery

The discovered server already carries its CA in `server.SilaCA`.

1. Add at the top of `ClientSample.cs`:

   ```csharp
   using System.Security.Cryptography.X509Certificates;
   using SiLA2.Utils.Extensions;   // provides GetCaFromFormattedCa()
   ```

2. Replace the `if (server != null)` branch in `FindServerChannel()`:

   ```csharp
   if (server != null)
   {
       Console.WriteLine($"Connecting to {server}");

       if (string.IsNullOrEmpty(server.SilaCA))
           throw new InvalidOperationException("Server did not announce a CA certificate; cannot validate it.");

       X509Certificate2 ca = server.SilaCA.GetCaFromFormattedCa();
       serverChannel = await clientSetup.GetChannel(server.Address, server.Port,
                                                    acceptAnyServerCertificate: false, ca: ca);
   }
   ```

> **Limit:** you trust whatever CA is announced on the network. That stops eavesdroppers and wrong-host mistakes, but not a device that fakes discovery answers. For that, use B2.

### 3.5 Option B2: Check using a copied `ca.crt` file

1. Copy `ca.crt` from the I.DOT PC (see [2.1](#21-the-four-certificate-files)). **Only `ca.crt`, never `ca.key`.**
2. Put it in the client project, e.g. `Certificates\ca.crt`, and have it copied to the output folder via `IDot.SiLA2.Samples.CSharp.csproj`:

   ```xml
   <ItemGroup>
     <Content Include="Certificates\ca.crt">
       <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>
     </Content>
   </ItemGroup>
   ```

3. Load it and use it in **both** branches of `FindServerChannel()` (add the `using` lines from 3.4):

   ```csharp
   var caPath = Path.Combine(AppContext.BaseDirectory, "Certificates", "ca.crt");
   X509Certificate2 ca = X509Certificate2.CreateFromPemFile(caPath);

   if (server != null)
   {
       serverChannel = await clientSetup.GetChannel(server.Address, server.Port,
                                                    acceptAnyServerCertificate: false, ca: ca);
   }
   else
   {
       serverChannel = await clientSetup.GetChannel(fqhn!, port,
                                                    acceptAnyServerCertificate: false, ca: ca);
   }
   ```

> If the server ever creates a new CA, this copy stops matching. Back up the server's files ([2.3](#23-common-tasks)) to avoid that.

### 3.6 Library behaviour worth knowing

Checked against SiLA2.Utils / SiLA2.Client **7.5.4**, the version this sample uses.

- **`acceptAnyServerCertificate` and `ca` together:**

  | `acceptAnyServerCertificate` | `ca` | Result |
  |---|---|---|
  | `true` | ignored | Any certificate accepted |
  | `false` | server's CA | Accepted only if signed by that CA |
  | `false` | `null` | **Always fails.** Don't use this combination. |

- **Always `https://`.** The library builds every address as `https://host:port`. There's no `http://` option.
- **Connecting by IP is fine with the check on.** The server certificate is issued to `CN=SiLA2`, not to an IP or host name. The library ignores that mismatch and only checks the CA.
- **Different defaults:** `Configurator.GetChannel(...)` defaults to `acceptAnyServerCertificate = true`, while `IGrpcChannelProvider.GetChannel(...)` defaults to `false`. Always pass the value explicitly.
- **Connections are reused per `host:port`.** A second `GetChannel` call for the same address returns the first connection, **ignoring new certificate settings**. Choose the mode before the first call.

---

## 4. Potential issues and troubleshooting

**Quick test first:** connect with the certificate check **off** (mode A).

- **It works:** the network is fine, so the problem is certificates. See 4.1 and 4.2.
- **It still fails:** the problem is the network or the server. See 4.3.

### 4.1 On the I.DOT PC (certificate files)

| Problem | What you see | Fix |
|---|---|---|
| **Server can't save its certificate files** (protected folder such as `C:\Program Files`, or an account without write access) | A warning in the server log. Clients using a copied `ca.crt` fail **after every restart**, because a new CA is created each time. | Give the server's account write access to the certificate folder. Check that all four files exist after a restart. |
| **Only one file of a pair is left** (often after deleting files by hand) | "Error while trying to create certificate" in the server log. The server may not start. | Delete both files of that pair and restart (see [2.3](#23-common-tasks)). |
| **`ca.key` deleted, `ca.crt` still there** | Clients using a copied `ca.crt` suddenly fail. | The server made a new CA. Give those clients the new `ca.crt`, and keep backups in future. |
| **Reinstall or PC swap** | Clients using a copied `ca.crt` fail. | Restore the backed-up files before the first start, or hand out the new `ca.crt`. |
| **A `.key` file was copied off the PC** | Nothing visible. | Start completely fresh (see [2.3](#23-common-tasks)). |

### 4.2 On the client (certificate check)

| Problem | What you see | Fix |
|---|---|---|
| **Client has the wrong `ca.crt`, or none** | "The SSL connection could not be established" / "remote certificate was rejected" | Give the client the right CA (3.4 / 3.5). Compare the files with `certutil -dump ca.crt`. |
| **Check on, but `ca` is `null`** | Always fails | Always pass a CA with `acceptAnyServerCertificate: false`. |
| **Client PC clock is wrong** (common on offline PCs) | Same SSL error, only with the check on | Set the client's date and time correctly. Certificates are "not yet valid" for a clock that's behind. |
| **Option B1 on a Linux client** | Reading the CA from discovery fails on Linux only | Use Option B2 or A on Linux. The library reads the discovered CA assuming Windows line endings. *Not tested; treat as a known risk.* |
| **New certificate setting has no effect** | Old behaviour continues | The connection was reused (see [3.6](#36-library-behaviour-worth-knowing)). Restart the client. |
| **Client uses plain `http://`** | Connection fails or drops immediately | The I.DOT only accepts encrypted connections. Use the client's "accept any / self-signed certificate" option (see [1.2](#12-steps)). |

### 4.3 Network

| Problem | What you see | Fix |
|---|---|---|
| **Discovery finds nothing** | "No connection automatically discovered…" | Allow UDP 5353, set `Connection:ServerDiscovery:NIC` to the right network adapter, or connect directly with `FQHN` / `Port` in `appsettings.json`. |
| **Connection refused or timeout** | Fails even with the check off | Check `FQHN` / `Port` (default `13745`), that the I.DOT SiLA 2 server is running, and that its firewall allows the port. |

---

## Reference

- Connection code: [`ClientSample.cs`](../ClientSample.cs) → `FindServerChannel()`
- Connection settings: [`appsettings.json`](../appsettings.json)
- Library versions: `SiLA2.Client`, `SiLA2.Core`, `SiLA2.Utils` **7.5.4** (see [`IDot.SiLA2.Samples.CSharp.csproj`](../IDot.SiLA2.Samples.CSharp.csproj)). Re-check this guide when upgrading.
- [SiLA 2 C# library](https://gitlab.com/SiLA2/sila_csharp) · [SiLA 2 standard](https://gitlab.com/SiLA2)
