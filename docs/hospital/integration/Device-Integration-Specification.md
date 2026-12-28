# Device Integration Specification

**Audience:** integration engineers at medical-device vendors.
**Basis:** this document comes only from the source code of the hospital system. Each subsection ends with a **Source:** line that names the files and methods it was taken from. Paths are relative to the application project folder. Where the code leaves a point open, the text says **Not specified in code**. Where a vendor might expect a feature that the code does not have, the text says **Not yet supported**. Section 8 lists all of these gaps.

**Conventions**

| Placeholder | Meaning |
|---|---|
| `<hospital-host>` | The host name of the hospital system's HTTPS site. The hospital supplies it. |
| `<interface-code>` | The code of the device interface the hospital creates for you: 2–30 letters, digits, `-` or `_`, stored in upper case. |
| `<interface-key>` | The secret key for that interface. It is shown to the hospital once. |
| `<system-app>` | The fixed sending-application name that the hospital system writes in MSH-3 of its own messages. It also writes `HOSPITAL` in MSH-4. |
| `<system-AE>` | The fixed default AE title of the hospital system. Each DICOM section can override it with an `AeTitle` or `CallingAe` setting. |

The code contains no protocol version claims, conformance certificates or IHE integration statements beyond the message structures described here. This document makes none.

---

## 1. Scope and how to connect

### 1.1 What a device can do

| Device kind (interface kind) | Direction | Transports |
|---|---|---|
| Laboratory analyser or its middleware (`LabResults`) | Results in. Orders out, when queried or pushed. | HTTPS, HL7 over MLLP (listen or dial-out), ASTM E1381/E1394 (listen or dial-out), POCT1-A (listen or dial-out) |
| ECG cart or ECG management system; Holter analysis station (`CardioResults`) | Measurements in | HTTPS, HL7 over MLLP |
| Sudomotor nerve function device (`NerveResults`) | Readings in | HTTPS, HL7 over MLLP |
| Bedside monitor or central station (`VitalSigns`) | Vital-sign sets, alarms and live waveforms in | HTTPS, HL7 over MLLP |
| Infusion pump or ventilator, or its gateway (`TherapyDevices`) | Readings in (display only). Infusion programmes out. | HTTPS, HL7 over MLLP. Programmes go out over MLLP to a gateway. |
| Modality, worklist broker, dental imaging station (`ImagingWorklist`) | Worklist out. Images, MPPS, storage commitment, dose SR and OB SR in. | HTTPS (worklist, file upload), DICOM |
| External record reader (`ClinicalRead`) | FHIR read | Outside the scope of this document |

Source: `Models/Context/Hospital/HospitalInterfaces.cs` (`HospitalInterfaceKind`); `BL/Hospital/HospitalMllpListener.cs` (`HospitalInterfaceInbound.MllpAsync`, `AstmAsync`, `PoctAsync`); `Controllers/HospitalInterfaceApiController.cs`.

### 1.2 Transports

| Transport | Who opens the connection | Configured by |
|---|---|---|
| HTTPS device API `api/hospital/interfaces/{code}/…` | The device | The hospital creates the interface and gives the vendor its code and key. |
| MLLP **Listen** (the default mode) | The device connects to the hospital system | The hospital sets `Hospital:Mllp:Listeners` (port, bind address, interface, key, allowed clients, protocol). |
| MLLP **Connect** (dial-out) | The hospital system connects to the device, which acts as the TCP server | The hospital sets `Mode: Connect`, `Host` and `Port`. The vendor supplies the device's address and port. |
| DICOM Modality Worklist SCP | The modality | `Hospital:Dicom:Worklist` |
| DICOM Storage / MPPS / Storage Commitment SCP | The modality | `Hospital:Dicom:Store` |
| DICOM Query/Retrieve SCU to the hospital archive | The hospital system | `Hospital:Dicom:Query` |
| Pump programme gateway (MLLP SCU) | The hospital system | Set per `TherapyDevices` interface on the Interfaces screen, as `host:port` |

When no listener is configured, no port opens. None of the device ports has a port number by default: the hospital must configure each one. The only built-in port default in the code is the development-only test receiver (see §7.4).

Source: `HospitalMllpListener.cs` (`HospitalMllpListenerOptions`, `HospitalMllp.Read/Validate`, `HospitalMllpListenerService.ExecuteAsync`); `HospitalDicomWorklist.cs`, `HospitalDicomStore.cs`, `HospitalDicomQuery.cs` (options and `Read`); `HospitalPumpPrograms.cs` (`Gateway`, `SaveGatewayAsync`); `Program.cs` (hosted-service registrations).

### 1.3 Security model

- **One key per interface.** The key is 24 random bytes written as 48 lower-case hex characters. Only its SHA-256 hash (hex) and its last 4 characters are stored. The key is shown once, when the interface is created and again when the key is rotated. Rotation replaces the hash, and the old key stops working at once. Switching an interface off also stops it at once. The key index is unique across the whole system.
- **Every message is checked.** Every HTTPS request, MLLP or ASTM or POCT message, DICOM picture and DICOM MPPS or commitment message opens the interface again from its key. The check is: the hash matches, the interface is active, its kind is the expected one, and its code matches (case-insensitive). A key longer than 200 characters is refused.
- **The interface acts for an employee.** Each interface acts as the employee who created it. That employee must be active, must belong to the interface's company, and must hold the module right the message needs at that moment:

| Message type | Right needed |
|---|---|
| Laboratory results, queries, POCT | Lab |
| ECG, Holter, nerve readings | Consult |
| Vital signs, alarms, waveforms, therapy readings | Admit |
| Worklist, images, dose | Rad (radiology); File Manager rights for files |

  If the employee may not act, the message is refused.
- **HTTPS.** The device sends the key in the `X-Interface-Key` header. A wrong, inactive or other-kind key gets a bare `401`, and nothing is read. A form body (`application/x-www-form-urlencoded` or `multipart/form-data`) is refused with `415` before the key is checked. No session and no cookie are used. The controller does not itself force HTTPS: **Not specified in code** (this depends on deployment).
- **MLLP, ASTM and POCT.** These protocols carry no credential, so the hospital puts the interface code and key in the listener's configuration. Further rules:
  - **Bind address.** A listener binds to `127.0.0.1` unless `Bind` is set.
  - **Allowed clients.** If `AllowedClients` is given, only those exact IP addresses are accepted, compared after IPv4-mapped IPv6 normalisation. Others are closed and logged.
  - **Dial-out targets.** A dial-out goes only to a private address unless `AllowPublic: true` is set. Private means loopback, 10/8, 172.16/12, 192.168/16, 169.254/16, fc00::/7 or fe80::/10.
  - **Rejected addresses.** Multicast, broadcast and "any" addresses are always refused. The check runs on the resolved address at each dial, and once more at start-up when `Host` is written as an IP literal.
- **DICOM.** DICOM carries no credential either. The worklist port is tied to one ImagingWorklist interface and its key, and it may be limited to `AllowedCallingAEs`. The store port accepts only calling AE titles listed under `Devices`, each with its own ImagingWorklist interface and key. An association with the wrong called AE is rejected. An unknown calling AE is rejected and logged, at most once a minute per AE and address.
- **TLS.** **Not yet supported** for MLLP, ASTM, POCT or DICOM. The code opens plain TCP sockets and plain DICOM servers.

Source: `BL/Hospital/HospitalInterfaceService.cs` (`HospitalInterfaceRules.NewKey/Hash`, `ByKeyAsync`, `CreateAsync`, `RotateAsync`, `ToggleAsync`); `HospitalMllpListener.cs` (`HospitalInterfaceInbound.OpenWhyAsync`, `BindAsync`, `HospitalMllp.DialAllowed/IsPrivate/Allowed`, `ListenAsync`, `DialAsync`); `HospitalInterfaceApiController.cs` (`DeviceRawBodyAttribute`, `OpenAsync`); `HospitalDicomStore.cs` (`OnReceiveAssociationRequestAsync`, `ShouldLog`); `HospitalDicomWorklist.cs` (`CallingAllowed`); `Models/Context/Hospital/HospitalInterfaces.cs` (unique `KeyHash` index).

### 1.4 What the hospital configures and what the vendor supplies

| Item | Hospital | Vendor |
|---|---|---|
| Interface (code, name, kind) and its key | Creates it on Hospital > Interfaces | Stores the key in the device or middleware (HTTPS) |
| MLLP/ASTM/POCT listener port, bind address and allowed clients | Configuration | Device points at it |
| Dial-out target | Configuration (`Host`, `Port`) | Supplies the device's address and port |
| Analyser device name (MSH-3, ASTM H-5) | Maps the device's codes to analytes on the analyser-codes screen | Sends a stable device name |
| Order push step (`Collected` or `Received`) and analyser name | Interfaces screen | — |
| Whether the patient's name is sent in orders | Interfaces screen (default: send) | — |
| DICOM AE titles, ports, devices, rooms, commitment address | Configuration | Supplies the calling AE title and the storage-commitment SCP address |
| Pump gateway `host:port` | Interfaces screen | Supplies the gateway address |

Source: `HospitalController.Interfaces.cs` (all actions); `HospitalInterfaceService.cs` (`SetSendsNameAsync`, `SetSendsOrdersAsync`); `HospitalLabDeviceService.cs` (`MapAsync`); `HospitalPumpPrograms.cs` (`SaveGatewayAsync`).

---

## 2. Common rules for all HL7 v2 links

### 2.1 HTTPS device API

| Method and path | Interface kind | Body size limit | Response |
|---|---|---|---|
| `POST api/hospital/interfaces/{code}/hl7` | LabResults | 1,000,000 bytes | HL7 ACK, `application/hl7-v2` |
| `POST …/{code}/ecg` | CardioResults | 28,000,000 bytes | HL7 ACK |
| `POST …/{code}/nerve` | NerveResults | 1,000,000 bytes | HL7 ACK |
| `POST …/{code}/vitals` | VitalSigns | 1,000,000 bytes | HL7 ACK |
| `POST …/{code}/therapy` | TherapyDevices | 1,000,000 bytes | HL7 ACK |
| `POST …/{code}/images?accession=&name=` | ImagingWorklist | 61 MiB request (files up to 60 MiB) | JSON `{ok, accession, image}` (200) or `{ok:false, accession, error}` (422) |
| `GET …/{code}/worklist?modality=&format=` | ImagingWorklist | — | JSON array, or `format=hl7`: MLLP-framed ORM^O01 batch |

- **Request body.** The body is the raw message, read in the character set its MSH-18 names (§2.2); UTF-8 when MSH-18 is empty or the body starts with a UTF-8 byte order mark. MLLP framing bytes around a pasted message are tolerated.
- **Status codes.** A wrong key gets `401`. A form body gets `415`. Otherwise the HTTP status is `200`, and the HL7 ACK carries the outcome. The images endpoint is the exception: it returns `422` on refusal.
- **Not available over HTTPS.**
  - ASTM and POCT1-A messages: **Not yet supported** (the `/hl7` path reads only HL7).
  - The HL7 host query (QBP^Q11) and order download: **Not yet supported** (MLLP only).

Source: `Controllers/HospitalInterfaceApiController.cs` (all actions); `HospitalMllpListener.cs` (`HospitalInterfaceInbound.LabAsync`, `Unframe`).

### 2.2 MLLP framing and session

- **Framing.** Each frame is `<VT 0x0B> message <FS 0x1C><CR 0x0D>`. Bytes before a start byte are dropped as line noise.
- **Frame size.** The maximum frame size is 1,000,000 bytes. A larger unfinished frame closes the connection.
- **Character set.** An inbound frame (and an HL7 body over HTTPS) is decoded in the set its MSH-18 names (the first repetition): `8859/1` to `8859/9` and `8859/15` (use `8859/6` for Arabic); anything else, an empty MSH-18 included, is read as UTF-8 (`UNICODE UTF-8`). Our ACKs and outbound messages are always sent in UTF-8, and their text is ASCII.
- **Connections.** At most 16 accepted connections at once, shared by all listening ports of the service. Dialled links are not counted. An extra client is closed.
- **Idle timeout.** A connection with no inbound bytes for 5 minutes is closed.
- **One ACK per message.** Each inbound message is answered with one framed ACK, in order, on the same connection.
- **Unexpected errors.** An exception during filing is answered `AR` with the text "not filed".
- **Dial-out.** The connect attempt times out after 10 s. After a failure, the system waits 5, 10, 20, 40, then 60 s (at most) before dialling again. After a session that worked and then ended, the wait restarts at 5 s. The host name is resolved again at each dial. One dialled link is allowed per interface, and an interface may not be both listened for and dialled.
- **Same session code.** A dialled session behaves exactly like an accepted one: same protocol handling, same ACKs.

Source: `HospitalMllpListener.cs` (`HospitalMllp.TryTake`, `CharsetOf`, `EncodingOf`, `Frame`, `MaxFrame`, `Backoff`, `Validate`; `HospitalMllpListenerService.ListenAsync`, `DialAsync`, `ServeAsync`, `_connections`, `Idle`).

### 2.3 Parsing conventions (all HL7 readers)

- **Encoding characters.** The separators are taken from the message itself (MSH-1 field separator, MSH-2 component, repetition, escape and subcomponent characters).
- **Segment endings.** Segments end with CR. CRLF and LF are tolerated. A leading BOM is stripped.
- **Escapes in OBX-5.** In laboratory OBX-5 values, `\F\ \S\ \T\ \R\ \E\` are decoded. Other escape sequences (`\H\ \N\ \Xhh\ \.br\`) are kept as received.
- **Required fields.** MSH-3 component 1 (the device name) and MSH-10 (the control ID) are required by every reader. A message without them is refused.

Source: `BL/Hospital/HospitalHl7.cs` (`ParseOru`, `Unescape`); `HospitalDeviceVitalService.cs` (`Parse`).

### 2.4 The acknowledgement the hospital system returns

```
MSH|^~\&|<system-app>|HOSPITAL|<your MSH-3>|<your MSH-4>|<yyyyMMddHHmmss UTC>||ACK^R01^ACK|ACK<yyyyMMddHHmmssfff>|P|<your MSH-12>
MSA|<AA|AE|AR>|<your MSH-10>|<optional text, escaped, at most 80 chars>
```

- **AA**: accepted. A recognised duplicate is also answered AA, because there is nothing left to do.
- **AE**: the message was read, but part of it was not filed. MSA-3 says what.
- **AR**: the message was refused. MSA-3 says why, or says `refused` when the key no longer opens the interface.
- MSH-5 and MSH-6 repeat your MSH-3 and MSH-4 when your message uses the standard delimiters `^~\&`; otherwise they are left empty. MSH-12 repeats your version when it is 2.3 to 2.8.2, else it is `2.5`. This holds over MLLP and HTTPS.
- OUL^R22 gets an ACK^R22 instead (§3.2).

Source: `HospitalInterfaceService.cs` (`HospitalInterfaceRules.Ack`, `AddressTo`, `AckCode`, `ControlId`); `HospitalMllpListener.cs` (`LoggedAsync`, `MllpAsync`).

### 2.5 Message log

Every filed message writes one row to the interface's message log, `HospitalInterfaceMessages`:

| Column | Content |
|---|---|
| Time | When the message was received |
| Channel | `HTTPS`, `MLLP`, `ASTM`, `POCT`, `DICOM` or `SIM` |
| ACK | `AA`, `AE` or `AR` |
| Message ID | At most 60 characters |
| Detail | At most 500 characters |

No message body is kept in this log. If the row cannot be written, the device still gets its ACK.

These are not logged:
- worklist reads, over HTTPS (`worklist`) or DICOM (C-FIND): a broker polls them every minute or so, and each read already sets the interface's last-used time;
- a message whose key opens no interface (no interface exists to log it on);
- live waveform messages after the first of a stream.

Source: `HospitalMllpListener.cs` (`LoggedAsync`); `HospitalInterfaceService.cs` (`HospitalInterfaceHealthRules.LogRow`); `HospitalInterfaceApiController.cs` (`Images`, `Worklist`); `HospitalWaveform.cs` (`HospitalWaveInbound.ReceiveAsync`).

---

## 3. Laboratory analysers (`LabResults`)

### 3.1 HL7 ORU^R01 results

**Direction:** device to hospital system. **Transport:** HTTPS `/hl7`, MLLP Listen or Connect.

| Field | Read as |
|---|---|
| MSH-3.1 | Device name. It keys the code map and the duplicate check, cut to 60 characters. |
| MSH-9 | Must start `ORU^R01`. An `OUL^R22` is routed to §3.2. Anything else gets AR. |
| MSH-10 | Control ID, used for the duplicate check and the ACK. |
| PID-3.1 (every repetition) | Checked against the order's patient file number (MRN). A file number merged into that patient (merges of merges, up to 5 steps) also counts. If no PID-3 is sent, no check is made. |
| OBR-2.1, else OBR-3.1 | The accession number of the lab order. Each OBR's results (the OBX that follow it, up to the next OBR) are filed on that OBR's order. |
| OBX-3.1 / OBX-3.2 | Result code and text |
| OBX-5 | Value, with escapes decoded (§2.3) |
| OBX-6.1 | Units |
| OBX-11 | Result status: `F` (final) and `C` (corrected) are filed. Every other value is skipped. |

OBX-7 (reference range) and OBX-8 (abnormal flags) are not read. The hospital system computes its own flags.

**Several orders in one message.** A message with more than one OBR is split into one message per order. Each copy keeps MSH (with MSH-10 `<control>-<n>`), PID and PV1, then that OBR and its OBX; ORC segments are ignored. The copies are filed one after another, each with its own duplicate check, patient check and transaction. One ACK comes back under your MSH-10: **AA** if every order was taken (or had been already), **AE** if some were, **AR** if none was. For AE and AR, MSA-3 names the orders not taken whole, with the reason (cut to 80 characters; the message log keeps the full line). A resend of the same message is answered AA, and nothing changes.

**How the order is matched and filed**
1. **Find the order.** The order is the lab order of the interface's company whose accession number equals OBR-2 or OBR-3. The message is refused if any of these apply:
   - no such order;
   - the PID-3 patient differs from the order's patient;
   - the order is verified (locked);
   - the order is not yet collected.
2. **Find the analyte for each OBX.** First the device's code map is searched, by device name and device code, case-insensitive. If there is no mapping, the analyte's own code is used. The OBX line is skipped, and named in MSA-3, if it is not final, its code is unknown, or its unit differs from the analyte's.
3. **Unit comparison.** Case and spaces are ignored. These notations are treated as equal: `x10⁹/L`, `10^9/L`, `10*9/L` and `10E9/L`; also `µ`, `μ` and `mc`. No other conversion is made.
4. **Filing.** Filed values merge with values already entered on the bench. The order becomes *resulted*, never *verified*. A collected order is marked received in the same transaction, but only if at least one result was filed.

**ACK codes**

| Outcome | ACK |
|---|---|
| Every OBX filed | AA |
| Duplicate | AA, with "Already received: nothing changed" |
| Some OBX filed, some skipped | AE, with the skipped codes and reasons |
| Nothing filed, or refused | AR, with the reason |

**Duplicates.** A message is a duplicate if the same device name and control ID were received before with a status other than Refused or Duplicate. A refused message may therefore be sent again with the same control ID. The raw message is kept once per receipt.

Source: `HospitalHl7.cs` (`ParseOru`, `Files`, `PatientDiffers`); `BL/Hospital/HospitalLabDeviceService.cs` (`ReceiveAsync`, `FormerMrnsAsync`, `HospitalLabDeviceRules.Unit/SameUnit/Status/ReceivesSpecimen`); `HospitalHl7Tester.cs` (`LabProblem`); `HospitalMllpListener.cs` (`LabAsync`).

### 3.2 HL7 OUL^R22 results (laboratory analytical workflow style)

**Transport:** HTTPS `/hl7`, MLLP.

**Structure read:** `MSH`, an optional `PID` (with PV1 ignored), then for each specimen: `SPM`, optional specimen-level `OBX` (ignored), then one or more `OBR`, each followed by its result `OBX`.

| Field | Read as |
|---|---|
| SPM-2 | Specimen ID. The placer ID is used, else the filler ID (first subcomponent). If SPM-2 is empty, the first OBR-2 or OBR-3 is used. |
| PID-3 (every repetition, before the first SPM) | Patient check, as in §3.1 |

Each specimen is turned into an ORU^R01 with control ID `<MSH-10>-<n>`. It is then filed exactly as in §3.1, in its own transaction, one after another.

The answer is an `ACK^R22` (MSH-12 `2.5.1`) with an `MSA` segment:
- **AA** when every specimen was filed (or had been already);
- **AR** when none was;
- **AE** otherwise.

There is one `ERR` segment per specimen that was not filed whole:
- ERR-2 = `SPM^<n>^2`;
- ERR-3 = `204^Unknown key identifier^HL70357` (no such order, or patient mismatch), or `207^Application internal error^HL70357` (any other reason);
- ERR-4 = `E`;
- ERR-8 = `<accession>: <reason>`, at most 200 characters.

Source: `HospitalHl7.cs` (`IsOul`, `SplitOul`, `OulCode`, `ErrCode`, `AckR22`); `HospitalMllpListener.cs` (`OulAsync`).

### 3.3 Host query (HL7 QBP^Q11 to RSP^K11, then OML^O33 and ORL^O34)

**Transport:** MLLP only, Listen or Connect.

**The query.** MSH-9 must be `QBP^Q11` or `QBP^WOS`.

| Field | Read as |
|---|---|
| QPD-1 | Query name: empty or `WOS`. Anything else gets AE. |
| QPD-2 | Query tag, required, cut to 32 characters |
| QPD-3 | Specimen IDs, repeated. The placer ID is used, else the filler ID. Each is cut to 30 characters. At most 50 are read. |
| MSH-3 | Selects the analyser's code map. If it is empty, the interface's configured analyser name is used. |

**The immediate answer** is an RSP^K11 (MSH-10 = `R-<your MSH-10>`):

| Segment | Content |
|---|---|
| MSA-1 | `AA` for OK or NF. `AR` otherwise. |
| QAK-1 | Your tag |
| QAK-2 | `OK` (an order goes out or is already out), `NF` (no information), `AE` (the query cannot be read) or `AR` (the key no longer opens a lab interface, the employee lacks rights, or an internal error) |
| QAK-3 | `WOS^Work Order Step^IHE_LABTF` |
| QPD | Your QPD, echoed |

The NF answer is the same bytes whatever the reason. The reason goes only to the hospital's log.

**When an order is sent.** A specimen is ordered only if all of these hold:
- it is a lab order of the interface's company;
- its status is *collected* or *received*;
- it still has analytes without a result;
- those analytes have a code for this analyser.

Analytes with no code are not sent, and they are logged as "not mapped".

**The orders.** After the RSP, each order goes out as an OML^O33, one at a time:

| Field | Content |
|---|---|
| MSH-9 | `OML^O33^OML_O33` |
| MSH-10 | `Q-<16-hex fingerprint>-<n>` |
| MSH-12 | `2.5.1` |
| MSH-5 | The analyser name |
| PID-3 | `<MRN>^^^HOSPITAL^MR` |
| PID-5 | Name in one component. Empty when the interface does not send names, and always empty for a restricted record. |
| PID-7 | Birth date `yyyyMMdd` |
| PID-8 | `M`, `F` or `U` |
| SPM-2 | Accession number |
| SPM-17 | Collection time, ward clock, `yyyyMMddHHmmss` |

Then, for each test: `ORC|NW|<accession>`, `TQ1-9` priority (`S` stat or `R` routine), and `OBR|n|<accession>||<device code>`.

**The analyser's ORL^O34**
- It is matched by MSA-2 equal to the OML control ID, and must arrive within **30 s** (`OrlWaitSeconds`).
- MSA-1 `AA` means the order was taken.
- `AE` or `AR` means it was answered. Refused tests are named by an `ERR` with ERR-2 `OBR^<n>` (reason in ERR-8, else ERR-3.2), or by an `ORC` with `UA`, `DE` or `UX` before an `OBR` whose OBR-4 names the code.
- An `AR` that names no test refuses all of them.
- An ORL matching no waiting order is ignored and not answered.
- Query-driven orders are **not retried**: the analyser is expected to ask again.

**Limits.** At most 50 orders may wait on one link. An order for the same specimen and the same set of codes that is already waiting is not sent twice (it is logged "already sent", and QAK is still OK).

Source: `HospitalHl7.cs` (`IsQbp`, `ParseQbp`, `Rsp`, `QueryPlan`, `Oml`, `ParseOrl`, `OrlWaitSeconds`, `SameCodes`); `HospitalMllpListener.cs` (`Hl7QueryAsync`, `Hl7QueryOrderDoneAsync`, `BuildAsync`, `ServeAsync`); `HospitalAstmQuery.cs` (`Build`, `MaxSpecimens`).

### 3.4 Order push without a query (HL7 OML^O33, ASTM)

- **When.** If the hospital sets an interface's step to *Collected* or *Received*, each order reaching that step is queued for that interface. There is one waiting row per order and interface.
- **Polling.** An open link (listened or dialled) checks for waiting orders every **10 s** while the line is free.
- **HL7 links.** The order goes out as an OML^O33 (same layout as §3.3), with MSH-10 = `D-<outbox id>`. The link waits 30 s for an ORL^O34.
  - **AA**: taken.
  - **AE or AR**: answered. It is not retried, and the refused tests are logged.
  - **Silence, or a closed link**: one try is counted.
  - After **6** tries the order stops being sent and shows as stuck.
- **ASTM links.** The order goes out as the ASTM answer message (§3.5). If the analyser takes the transfer, the order is sent. If the transfer fails, one try is counted.
- **Nothing left to send.** An order with nothing left to send (already resulted, no codes, gone) is closed with its reason. At most 10 such rows are skipped in one look.

Source: `BL/Hospital/HospitalOrderDownload.cs` (`MaxTries`, `PollSeconds`, `Prefix`, `Rows`, `Done`, `Failed`); `HospitalMllpListener.cs` (`NextDownloadAsync`, `Hl7DownloadAsync`, `AstmDownloadAsync`, `DownloadDoneAsync`, `ServeAsync`, `ServeAstmAsync`); `Models/Context/Hospital/HospitalInterfaces.cs` (`SendsOrdersOn`, `AnalyserDevice`, `HospitalInterfaceOutboxRow`).

### 3.5 ASTM (E1381 link, E1394 records)

**Transport:** a TCP port with `"Protocol": "ASTM"`, Listen or Connect. Laboratory interfaces only.

**Link layer (receiving)**
- `ENQ` is answered `ACK`.
- **Frame format:** `<STX> n text <ETB|ETX> c1 c2 <CR><LF>`.
- **Checksum:** the sum of the bytes from `n` through ETB or ETX, modulo 256, as two hex digits.
- A bad checksum or a wrong frame number gets `NAK`.
- A repeat of the previous frame gets `ACK` and is not taken twice.
- A frame longer than 256 bytes (240 bytes of text plus overhead) gets `NAK`.
- `EOT` ends the message.
- **Size limit:** 1,000,000 bytes per message. A larger message closes the connection.
- **Character decoding:** the text is decoded as UTF-8 if it is valid UTF-8, else as Latin-1.

**Link layer (sending)**
- The system sends `ENQ`.
- If the analyser answers `NAK` (busy), the system asks again after **10 s**, at most **6** times.
- If the analyser answers `ENQ` (contention), the analyser goes first, and the answer waits **20 s**.
- Each frame is retried up to **6** times on `NAK`. An `EOT` from the analyser in place of `ACK` counts as `ACK`.
- If no reply arrives within **15 s**, the system sends `EOT` and abandons the transfer.
- Records longer than 240 characters continue in ETB frames. Frame numbers run 1 to 7, then 0.
- Text is encoded as Latin-1 when every character fits, else as UTF-8.

**Records read**

| Record | Field | Read as |
|---|---|---|
| H | H-2 | Delimiters (field, repeat, component, escape) |
| H | H-3 | Message control ID |
| H | H-5.1 | Device name. If empty, `ASTM` is used. |
| O | O-3.1, else O-4.1 | Specimen ID (the accession number) |
| R | R-3 | Test code: the 4th component; if that is empty, the first non-empty component after it; else the first non-empty component |
| R | R-4 | Value |
| R | R-5 | Units |
| R | R-6 | Reference range |
| R | R-7 | Flag |
| R | R-9 | Status: `F`, `V` and empty are final; `C` is a correction; anything else is not filed |

Each O record (with its R records) becomes an ORU^R01 and is filed exactly as in §3.1.
- Control ID: H-3, cut to 40 characters, else `ASTM-<16-hex SHA-256 of the message>`, with `-<n>` added when there are several orders.
- The ASTM link ACK says only that a frame arrived whole. **No content-level answer** is returned to the analyser. Outcomes go to the message log.

**Host query (H, Q, L).** A message whose records include a `Q` is a query.

| Field | Read as |
|---|---|
| Q-3 | Specimen IDs: component 2, else component 1, repeats allowed. `ALL` is ignored. At most 50 are read, each cut to 30 characters. |
| Q-13 = `A` | Cancels the request (nothing is asked) |

The answer is sent on the same link once the analyser releases the line:

```
H|\^&|||<system-app>|||||||P|LIS2-A2|<ward time>
P|n|<MRN>|||<name or empty>||<yyyyMMdd>|<M|F|U>
O|1|<specimen>||^^^c1\^^^c2|<R|S>||<collected>||||N||||||||||||||O
L|1|N
```

When nothing can be ordered, the answer is `H` then `L|1|I`, the same whatever the reason. Ordering rules are those of §3.3.

Source: `BL/Hospital/HospitalAstm.cs` (`Checksum`, `Frames`, `Encode`, `Decode`, `Parse`, `Status`, `ControlId`, `ToHl7`, `HospitalAstmReceiver`); `BL/Hospital/HospitalAstmQuery.cs` (`Looks`, `Parse`, `Build`, `Answer`, `HospitalAstmSender`); `HospitalMllpListener.cs` (`ServeAstmAsync`, `SendAstmAsync`, `FileAstmAsync`, `AstmAsync`, `AstmQueryAsync`).

### 3.6 Point-of-care devices (POCT1-A XML)

**Transport:** a TCP port with `"Protocol": "POCT1A"`, Listen or Connect. Laboratory interfaces only.

- **Framing.** Each message is a complete XML document, from its root start tag to its closing tag, read as UTF-8. XML declarations and comments between documents are skipped.
- **Safety and size.** DTDs are prohibited. The maximum is 1 MiB per document; a larger one closes the connection.
- **Idle timeout.** 5 minutes.

**Elements read**

| Element | Use |
|---|---|
| `HDR/HDR.message_type@V` | Message type, else the root element's name |
| `HDR/HDR.control_id@V` | Control ID |
| `DEV/DEV.device_id@V` | Device name. It is remembered for the session from any message, normally `HEL.R01`. If none is given, `POCT` is used. |
| `SVC/SVC.role_cd@V` | `OBS` = patient test (the default). `LQC`, `ELC`, `CAL` or anything else = quality control. |
| `SVC/SVC.observation_dttm@V` | Read, but used only for the fingerprint control ID |
| `SVC/PT/PT.patient_id@V` | Patient file number (MRN) |
| `SVC/OPR/OPR.operator_id@V` | Operator, written in the collection note |
| `OBS/OBS.observation_id@V`, `OBS.value@V`, `OBS.value@U`, `OBS.normal_lo-hi_limit@V`, `OBS.interpretation_cd@V` | Observation code, value, unit, range and flag |

**Answers**
- Every message other than `ACK.R01` or `END.R01` is answered with `ACK.R01`:
  - `ACK.type_cd` = `AA`, `AE` or `AR`;
  - `ACK.ack_control_id` = your control ID;
  - an optional `ACK.note_txt` of at most 200 characters;
  - the system's own HDR control ID is a per-session counter.
- An `OBS.R01` is answered only after it has been filed.
- After `EOT.R01`, the system also sends `END.R01` with `TRM.reason_cd` = `NRM`.

**How a patient test is filed**
1. Find the patient by `PT.patient_id`. The patient must have an active stay.
2. Choose the laboratory test whose analytes (by code or by this device's code map) read **every** observation code. A test whose code contains `POC` is preferred, then the smallest such test.
3. Order that test on the stay, which also charges it to the bill.
4. Record the specimen as collected at the bedside, with a written reason.
5. File the results through §3.1, with every OBX status set to `F`.

If any step fails, the order is cancelled where possible and the test is refused.
- A quality-control test is answered AA and logged, but is never filed on a patient.
- **Control ID:** `HDR.control_id`, else `POCT-<16-hex fingerprint>`, with `-<n>` for each test.
- **Duplicates:** the same device and control ID again is answered AA with "Already received".
- **Message ACK code:** AA when all tests were filed, AR when none were, AE otherwise.
- `DST.R01` content, directives and operator lists are not processed: **Not yet supported**.

Source: `BL/Hospital/HospitalPoct.cs` (`Parse`, `ControlId`, `PickService`, `ToHl7`, `AckFor`, `EndFor`, `HospitalPoctFiling.ResolveAsync`, `HospitalPoctReceiver`); `HospitalMllpListener.cs` (`ServePoctAsync`, `PoctAsync`).

---

## 4. Cardiology and neurology devices

### 4.1 ECG results (`CardioResults`, HL7 ORU^R01)

**Transport:** HTTPS `/ecg`, MLLP.

| Field | Read as |
|---|---|
| OBR-2.1, else OBR-3.1 | The ECG study number. The study must exist, must not be an echo study, and must be in the *requested* state. |
| OBX-3.1 / OBX-3.2, matched case-insensitive | See the table below |

| Measurement | Codes and names accepted | Range accepted |
|---|---|---|
| Heart rate | `8867-4`, `147842`, `MDC_ECG_HEART_RATE`, `HR`, text "HEART RATE", "VENT RATE", "VENTRICULAR RATE" | 15–300 |
| PR | `8625-6`, `148066`, `MDC_ECG_TIME_PD_PR`, `PR`, "PR INTERVAL" | 40–600 |
| QRS | `8633-0`, `148065`, `MDC_ECG_TIME_PD_QRS`, `QRS`, "QRS DURATION" | 40–300 |
| QT | `8634-8`, `148064`, `MDC_ECG_TIME_PD_QT_GL`, `QT`, "QT INTERVAL" | 200–700 |
| Axis | `8632-2`, `147236`, `MDC_ECG_ANGLE_QRS_FRONT`, `AXIS`, "QRS AXIS", "R AXIS" | −180–180 |
| Rhythm | `8884-9`, `RHYTHM`, "DOMINANT RHYTHM", "BASIC RHYTHM", "HEART RHYTHM" | Text, at most 100 characters |
| Statement | `18844-1`, `11524-6`, `INTERP`, `INTERPRETATION`, or text containing INTERPRET, STATEMENT or DIAGNOSIS | Text |

- QTc is never taken from the device. The system calculates it.
- Values are saved as the device reading. A cardiologist still confirms and signs.
- **ACK codes:**
  - AA when everything was read;
  - AE "Not read: …" when some codes were not recognised;
  - AE "No ECG measurement in the message" when nothing was recognised;
  - AR for no study, a study that is not an ECG, an already-reported study, or a missing right.
- **OBX-11.** `F` (final), `C` (corrected) and an empty status are read; any other status (`P` preliminary, `R`, `I`, `X`, `D`, `W` ...) is not, and the ACK names the line "(not final)". This applies to ECG, Holter and nerve messages.
- **Duplicates.** A message whose control ID (MSH-10, first 60 characters) this interface already received and did not refuse (logged AA or AE) is answered **AA** with "Already received: nothing changed", and the study is not touched. The check runs after the rights check and before the study is read. A message without a control ID is never a duplicate. A refused message may be sent again with the same control ID. To retry after an AE, send a new control ID. A study that is already reported is never changed by a device.
- **ECG waveforms in DICOM** (12-lead or general ECG waveform storage) are accepted only by staff upload on the Cardiology screen. A device-channel upload of an ECG waveform is **Not yet supported**.

Source: `BL/Hospital/HospitalCardiologyService.cs` (`ImportAsync`, `HospitalEcgImportRules.FieldOf/Read`); `HospitalMllpListener.cs` (`EcgAsync`); `BL/Hospital/HospitalEcgWaveform.cs` (`SopClasses`); `Controllers/HospitalController.Cardiology.cs` (`Cardiology/{id}/Tracing`).

### 4.2 Holter summary (`CardioResults`, HL7 ORU^R01)

The path is the same as §4.1. When the study named in OBR-2 is a Holter study, the following names are read from OBX-3.1 or OBX-3.2, compared case-insensitive and exact:

| Field | Names accepted | Unit handling and range |
|---|---|---|
| Recording hours | HOURS, DURATION, RECORDING DURATION, ANALYSED/ANALYZED DURATION, RECORDING TIME | `min` and `d` are converted; 1–336 h |
| Total beats | BEATS, TOTAL BEATS, QRS COUNT, TOTAL QRS | 1,000–5,000,000 |
| Mean heart rate | HR_MEAN, MEAN HR, AVERAGE HR, AVG HR, MEAN/AVERAGE HEART RATE | 20–250 |
| Minimum heart rate | HR_MIN, MIN HR, MINIMUM HR, MINIMUM HEART RATE, SLOWEST HR | 15–250 |
| Maximum heart rate | HR_MAX, MAX HR, MAXIMUM HR, MAXIMUM HEART RATE, FASTEST HR | 30–300 |
| Ventricular ectopic beats | VE, VE BEATS, VES, PVC, PVCS, VENTRICULAR ECTOPICS / ECTOPIC BEATS | 0–1,000,000 |
| Supraventricular ectopic beats | SVE, SVE BEATS, SVES, PAC, PACS, SUPRAVENTRICULAR ECTOPICS / ECTOPIC BEATS | 0–1,000,000 |
| Longest pause | PAUSE, LONGEST PAUSE, LONGEST RR, MAX RR | `s` is converted to ms; 0–60,000 ms |
| AF burden | AF, AF BURDEN, AF %, AFIB BURDEN, ATRIAL FIBRILLATION BURDEN | 0–100 % |
| Rhythm | RHYTHM, DOMINANT RHYTHM, BASIC RHYTHM | Text |
| Statement | INTERP, INTERPRETATION, CONCLUSION, SUMMARY, STATEMENT, `18844-1`, `11524-6` | Text |
| PDF report | REPORT, PDF, FULL REPORT, HOLTER REPORT | OBX-5 `source^type^subtype^Base64^data`; must start with `%PDF-`; at most 20 MB |

- A pause of 3 s or more, or a minimum heart rate under 30, sets the *critical* flag.
- The PDF is kept on the patient's record. If it cannot be kept, the ACK becomes AE.
- ACK codes are as in §4.1.

Source: `BL/Hospital/HospitalHolter.cs` (`HospitalHolterRules.FieldOf/Read/EmbeddedPdf/IsPdf`, `MaxBytes`); `HospitalCardiologyService.cs` (`HolterAsync`); `HospitalMllpListener.cs` (`EcgAsync`); `HospitalInterfaceApiController.cs` (`Ecg`, 28,000,000 bytes).

### 4.3 Sudomotor nerve function device (`NerveResults`, HL7 ORU^R01)

**Transport:** HTTPS `/nerve`, MLLP.
- **Study.** OBR-2, else OBR-3, is the test number. The test must be in the *requested* state.
- **OBX-3 code or text.** The words are normalised to letters and digits, then matched:

| Reading | Matched by | Range |
|---|---|---|
| Foot or hand, left or right | `LF`, `RF`, `LH`, `RH` or `ESC…` forms; or FOOT/FEET or HAND(S) together with LEFT/L or RIGHT/R | 0–150 |
| Autonomic score | CAN or AUTONOMIC | 0–100 |
| Statement | INTERP, CONCLUSION, COMMENT or STATEMENT | Text |

- ACK codes and the duplicate check are as in §4.1.

Source: `BL/Hospital/HospitalNerveService.cs` (`HospitalNerveRules.FieldOf/Read`, `MaxEsc`, `ImportAsync`); `HospitalMllpListener.cs` (`NerveAsync`).

---

## 5. Bedside monitors, pumps and ventilators

### 5.1 Vital-sign sets (`VitalSigns`, HL7 ORU^R01)

**Transport:** HTTPS `/vitals`, MLLP. The same interface also carries alarms (§5.2) and waveforms (§5.3), which are told apart by message content.

| Field | Read as |
|---|---|
| MSH-3.1, MSH-10 | Device name and control ID (both required). Device name and control ID together form the duplicate key. |
| MSH-7 | Time of last resort |
| PID-3.1 | File number |
| PV1-3 | Bed = component 3, else component 1. Room = component 2 (used for operating theatres). |
| OBR-7 | Measurement time, if no OBX-14 is given |
| OBX-3.1 or OBX-3.2 | Parameter (table below) |
| OBX-5 | Number |
| OBX-6 | Unit. IEEE 11073 unit codes or names are translated to UCUM. |
| OBX-11 | `X`, `D` and `W` are skipped |
| OBX-14 | Measurement time |

**Time values** use the HL7 format `yyyyMMddHHmm[ss][±zzzz]`. A time without an offset is taken as server local time. A set dated more than 5 minutes in the future is refused.

| Parameter | Codes accepted | Units accepted |
|---|---|---|
| Heart rate | `8867-4`, `MDC_ECG_HEART_RATE`, `147842` | per-minute forms or empty |
| Pulse rate (used only if there is no heart rate) | `MDC_PULS_OXIM_PULS_RATE`, `MDC_PULS_RATE`, `149530` | per-minute |
| SpO2 | `59408-5`, `2708-6`, `MDC_PULS_OXIM_SAT_O2`, `150456` | `%` or empty |
| Respiratory rate | `9279-1`, `MDC_RESP_RATE`, `MDC_TTHOR_RESP_RATE`, `151562`, `151594` | per-minute |
| Systolic / diastolic BP | `8480-6`, `MDC_PRESS_BLD_NONINV_SYS`, `150021` / `8462-4`, `MDC_PRESS_BLD_NONINV_DIA`, `150022` | `mm[Hg]`, `mmHg` or empty. Both values are required. |
| Temperature | `8310-5`, `8331-1`, `MDC_TEMP`, `MDC_TEMP_BODY`, `150344`, `150364` | °C as sent; °F is converted |
| EtCO2 | `19889-5`, `MDC_AWAY_CO2_ET`, `151708` | mmHg; kPa is converted; 0–100 mmHg |

**Placing the set on a patient**
- The set is placed by bed and/or file number. If both are given, they must point to the same active admission; otherwise the set is refused.
- If the room or file number matches an operation in progress (or a recovery stay), the set goes to that operation's anaesthesia record instead.
- Values in an unknown unit, or outside the bedside entry ranges, are left out and named.

**ACK codes**
- **AA**: the set is waiting for a nurse.
- **AE**: some values were left out (named in MSA-3).
- **AA**: duplicate.
- **AR**: refused (no bed or patient, empty bed, patient not admitted, future time, no readable vital sign, message larger than 200,000 characters, or a missing right).

The set is never charted automatically. A nurse accepts it, and a set older than 12 hours cannot be accepted.

Source: `BL/Hospital/HospitalDeviceVitalService.cs` (`HospitalDeviceVitalRules.Codes/Unit/Read/Parse/Time/WhoRefusal/Ack/AcceptRefusal`, `ReceiveAsync`, `TheatreAsync`); `HospitalMllpListener.cs` (`VitalsAsync`).

### 5.2 Monitor alarms (HL7 ORU^R40)

These arrive on the `VitalSigns` interface. MSH-9 must be `ORU^R40`.

| Field | Read as |
|---|---|
| PID-3.1, PV1-3 | Placement, as in §5.1 |
| OBR-3.1, else OBR-2.1, else MSH-10 | Alert ID, used for the duplicate key (device + alert ID) |
| OBR-7, else OBX-14 of the event, else MSH-7 | Alarm time |
| OBX whose OBX-3 (component 1 or 2) or OBX-5 starts with `MDC_EVT_` | The event. Only the first event in a message is read. OBX-5 component 2 or 1 gives the text. |
| OBX-8 of the event | Priority: `PH`, `PM`, `PL`/`PN`. Type: `SP` (patient) or `ST` (technical). |
| `MDC_ATTR_EVENT_PHASE` = `end`, or `MDC_ATTR_ALARM_STATE` = `inactive` | The alarm ends |
| `MDC_ATTR_ALARM_PRIORITY`, `MDC_ATTR_ALERT_TYPE` | Priority and type, as alternatives to OBX-8 |
| First numeric OBX with a vital-sign code (§5.1) | The measurement the alarm is about |

**Defaults when the device does not say**
- **Type:** technical if the event name contains LEAD, PROBE, SENSOR, DISCONN, BATT, EQUIP or TECH; otherwise patient.
- **Priority:** low for a technical alarm, medium for a patient alarm.

**What happens next.** The alarm appears on the ward's nursing station.
- A **high** alarm not acknowledged within 2 minutes is escalated to the attending doctor, and after 5 minutes to the on-call doctor.
- A **medium** alarm escalates after 5 and 10 minutes.
- A **low** alarm is never escalated.

**ACK codes.** AA means the alarm was read. AR means it was refused, with the reason. The ACK never means that a nurse saw the alarm. Nothing is sent back to the device.

Source: `BL/Hospital/HospitalDeviceAlarms.cs` (`HospitalDeviceAlarmRules.IsAlarm/Flags/LooksTechnical/Parse/Escalation/Ack`); `HospitalMllpListener.cs` (`AlarmAsync`).

### 5.3 Live waveforms (HL7 ORU^R01 with NA or MA data)

These arrive on the `VitalSigns` interface. A message with at least one OBX whose OBX-2 is `NA` or `MA` is treated as live waveform data.

| Lead | OBX-3.1 code, or text ending in |
|---|---|
| ECG I / II / III | `131329` / `131330` / `131389`, or `ECG_ELEC_POTL_I` / `_II` / `_III` |
| Pleth | `150452`, or `PULS_OXIM_PLETH` |
| Respiration | `151780`, or `IMPED_TTHOR` / `RESP_WAVE` |

- **Samples.** OBX-5 holds the samples, separated by `^` or `~`. There must be from 2 to 5,000 samples, each a finite number.
- **Sample rate.** It is given by the next OBX with code `67980` or text ending `ATTR_SAMP_RATE`. The default is 125 Hz, and only 25–1,000 Hz is accepted. A trace longer than 10 s is dropped.
- **Storage.** Waveforms are held in memory only, for about 12 s, and are never written to the record.
- **ACK.** AA, or AR when the patient cannot be placed. Only the first message of a stream is logged.

Source: `BL/Hospital/HospitalWaveform.cs` (`HospitalWaveRules.Lead/IsLive/Parse`, `HospitalWaveHub`, `HospitalWaveInbound.ReceiveAsync`).

### 5.4 Infusion pumps and ventilators: readings (`TherapyDevices`, HL7 ORU^R01)

**Transport:** HTTPS `/therapy`, MLLP. These readings are **display only**: they are never charted.

- **Grouping.** Each OBR starts one device group. OBX segments before any OBR form a group of their own.
- **Device type.** OBR-4 containing `VENT` means a ventilator. `PUMP` or `INFUS` means a pump. Otherwise the type is decided by which parameters the group holds.
- **Placement and duplicates** follow §5.1 (bed and/or file number; device + control ID).

| Parameter | OBX-3 (component 1 or 2) | Unit | Range |
|---|---|---|---|
| Rate | `MDC_FLOW_FLUID_PUMP`, `157784` | mL/h | 0–2000 |
| Volume infused | `MDC_VOL_FLUID_DELIV(_TOTAL)` | mL (L converted) | 0–100,000 |
| VTBI | `MDC_VOL_FLUID_TBI(_REMAIN)` | mL | 0–100,000 |
| Drug | `MDC_DRUG_NAME_TYPE` | Text (OBX-5.2, else .1) | — |
| Pump state | `MDC_PUMP_STAT`, `MDC_PUMP_MODE` | Text | — |
| Ventilator mode | `MDC_VENT_MODE` | Text | — |
| Respiratory rate | `MDC_VENT_RESP_RATE`, `MDC_RESP_RATE` | /min | 0–80 |
| Tidal volume | `MDC_VOL_AWAY_TIDAL`, `MDC_VENT_VOL_TIDAL`, `151980` | mL | 0–3000 |
| PEEP | `MDC_PRESS_AWAY_END_EXP_POS`, `MDC_VENT_…`, `151976` | cmH2O (mbar/hPa converted) | 0–40 |
| FiO2 | `MDC_CONC_AWAY_O2_INSP`, `MDC_VENT_…` | % | 21–100 |
| Peak pressure | `MDC_PRESS_AWAY_INSP_PEAK`, `MDC_VENT_…` | cmH2O | 0–120 |

- A unit given as an MDC number with a name (for example `265266^MDC_DIM_MILLI_L_PER_HR`) is read by its name.
- **ACK codes:** AA when the reading is shown; AE when some values were left out; AA for a duplicate; AR when refused. The ACK never carries an order for the device.

Source: `BL/Hospital/HospitalTherapyDevices.cs` (`HospitalTherapyRules.Codes/InUnit/InRange/KindOf/Parse/Ack`); `HospitalMllpListener.cs` (`TherapyAsync`).

### 5.5 Infusion programmes to a pump gateway (HL7 RGV^O15, outbound)

**Direction:** hospital system to the pump gateway. The hospital sets the gateway as `host:port` on a real, active `TherapyDevices` interface.

**Message sent**

| Segment | Content |
|---|---|
| MSH | MSH-5 = pump ID, MSH-6 = `PUMP`, MSH-9 = `RGV^O15^RGV_O15`, MSH-12 = `2.6`, MSH-15/16 = `AL`, MSH-21 = `IHE_PCD_RGV_O15^IHE PCD^1.3.6.1.4.1.19376.1.6.1.3.1^ISO` |
| PID-3 | `<MRN>^^^HOSP` |
| PV1-3 | `^^<bed>` |
| ORC | `RE|<order id>^HOSPITAL` |
| RXG | RXG-4 = drug and dose, RXG-5 = VTBI with RXG-7 `mL`, RXG-15 = rate with RXG-16 `mL/h` |
| OBX 1 | `157784^MDC_FLOW_FLUID_PUMP` with unit `265266^MDC_DIM_MILLI_L_PER_HR` |
| OBX 2 | `157872^MDC_VOL_FLUID_TBI` (mL), only when a VTBI is set |

**Transport.** One MLLP frame on a new TCP connection. The system reads the reply until `FS`, with a 15 s overall timeout.

**Reading the reply**
- MSA-1 `AA` or `CA`: accepted.
- Any other code: rejected (MSA-3 is shown).
- No reply: failed.

**After sending**
- The pump's next reading (§5.4) is compared with the programme: the rate must be within 0.05 mL/h, and the drug name must match.
- The pump is never started remotely.
- Only one programme may wait per pump for 15 minutes.

**Network.** The gateway must be on the hospital's own network: loopback, 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 169.254.0.0/16, or IPv6 unique-local or link-local. A gateway written as an address outside these is refused when saved. A name is resolved at each send; the programme goes to the first private address it resolves to, and nothing is sent when it resolves to none (the nurse is told why).

**Not yet supported:** TLS.

Source: `BL/Hospital/HospitalPumpPrograms.cs` (`Build`, `Answer`, `Status`, `Mismatch`, `Gateway`, `GatewayFor`, `AddressRefusal`, `Pick`, `WaitMinutes`); `HospitalMllpListener.cs` (`HospitalMllp.DialAllowed`); `BL/Hospital/HospitalOutbound*.cs` (`TcpAsync`); `HospitalMllpListener.cs` (`TherapyAsync`, `VerifyAsync` call).

---

## 6. DICOM Conformance Statement

### 6.1 Implementation

| Item | Value |
|---|---|
| DICOM toolkit | An open-source .NET DICOM library; version not stated in this document |
| Implementation Class UID and version name | **Not specified in code** (toolkit defaults) |
| Network | DICOM Upper Layer over plain TCP. No TLS (**Not yet supported**). |
| Default bind address of each SCP | `127.0.0.1` (set `Bind` to listen elsewhere) |
| Default ports | None. A port must be configured. |

The application entities are:

| AE | Role | Configured by | Default AE title |
|---|---|---|---|
| Worklist SCP | MWL C-FIND SCP, Verification SCP | `Hospital:Dicom:Worklist` | `<system-AE>` |
| Store SCP | Storage SCP, MPPS SCP, Storage Commitment Push Model SCP, Verification SCP | `Hospital:Dicom:Store` | `<system-AE>` |
| Commitment reporter | Storage Commitment SCP, sending N-EVENT-REPORT as association requester | Uses the store AE title | — |
| Archive client | Study Root Query/Retrieve C-FIND and C-MOVE SCU | `Hospital:Dicom:Query` (`CallingAe`) | `<system-AE>` |

Source: `HospitalDicomStore.cs` (`HospitalDicomSetup`, `HospitalDicomStoreOptions`, `HospitalDicomStoreService`); `HospitalDicomWorklist.cs` (`HospitalDicomWorklistOptions`, `HospitalDicomWorklistService`); `HospitalDicomQuery.cs` (`HospitalDicomQueryOptions`); `HospitalDicomCommit.cs` (`HospitalDicomCommitClient`).

### 6.2 Association policies (SCPs)

- **Called AE title.** It must equal the configured `AeTitle` (trimmed, case-insensitive). Otherwise the association is rejected (permanent, service user, *called AE not recognised*).
- **Worklist calling AE.** If `AllowedCallingAEs` is not empty, the calling AE must be in that list. Otherwise the association is rejected with *calling AE not recognised*.
- **Store calling AE.** The calling AE must be one of `Devices[].CallingAe`. Otherwise the association is rejected with *calling AE not recognised*, and a warning is logged at most once a minute per AE and address. The device list is read at start-up, so a new device needs a restart.
- **Store port without devices.** If no device is configured, the store port does not open (fail closed).
- **Presentation contexts.** Each proposed context is accepted only for the abstract syntaxes listed in §6.3. Any other is rejected with *abstract syntax not supported*.
- **Association limits.** Maximum PDU size, the number of simultaneous associations and association timeouts: **Not specified in code** (toolkit defaults).
- **Release and abort.** Release requests are answered. Aborts are accepted silently.

Source: `HospitalDicomStore.cs` (`HospitalDicomStoreScp.OnReceiveAssociationRequestAsync`, `HospitalDicomStoreRules.Validate/Device/Accepts`); `HospitalDicomWorklist.cs` (`HospitalDicomWorklistScp.OnReceiveAssociationRequestAsync`, `CallingAllowed`).

### 6.3 Supported SOP classes and transfer syntaxes

| SOP class | UID | Role | Port |
|---|---|---|---|
| Verification | 1.2.840.10008.1.1 | SCP | Worklist and Store |
| Modality Worklist Information Model – FIND | 1.2.840.10008.5.1.4.31 | SCP | Worklist |
| Every storage SOP class the toolkit classifies as storage (images, SR, and others) | — | SCP | Store |
| Modality Performed Procedure Step | 1.2.840.10008.3.1.2.3.3 | SCP (N-CREATE, N-SET) | Store |
| Storage Commitment Push Model | 1.2.840.10008.1.20.1 | SCP (N-ACTION in; N-EVENT-REPORT out on a new association) | Store |
| Study Root Query/Retrieve – FIND | 1.2.840.10008.5.1.4.1.2.2.1 | SCU | Archive client |
| Study Root Query/Retrieve – MOVE | 1.2.840.10008.5.1.4.1.2.2.2 | SCU | Archive client |

The Query/Retrieve UIDs are the toolkit's defaults for a STUDY-level C-FIND or C-MOVE. The code does not name these UIDs.

| Port | Transfer syntaxes accepted |
|---|---|
| Worklist | Explicit VR Little Endian, Implicit VR Little Endian |
| Store | Explicit VR Little Endian, Implicit VR Little Endian, JPEG Baseline (Process 1), JPEG Lossless SV1 (Process 14), JPEG-LS Lossless, JPEG 2000 Lossless, JPEG 2000 (lossy), RLE Lossless |

Explicit VR Big Endian, Deflate, JPEG-LS near-lossless and video syntaxes are not accepted (**Not yet supported**). Which syntax is chosen when several are proposed: **Not specified in code** (toolkit behaviour). N-GET, N-DELETE and incoming N-EVENT-REPORT are answered `0x0118` (no such SOP class).

Source: `HospitalDicomStore.cs` (`Syntaxes`, `Accepts`, `OnNDeleteRequestAsync`, `OnNEventReportRequestAsync`, `OnNGetRequestAsync`); `HospitalDicomWorklist.cs` (`Syntaxes`, presentation-context loop); `HospitalDicomQuery.cs` (`Request`); `HospitalDicomRetrieve.cs` (`Request`).

### 6.4 Modality Worklist (C-FIND SCP)

**Matching keys accepted.** All other keys in the request are ignored.

| Key | Tag | Matching |
|---|---|---|
| Modality, inside the Scheduled Procedure Step Sequence | (0008,0060) in (0040,0100) | Exact, case-insensitive. Empty or `*` matches any modality. |
| Scheduled Procedure Step Start Date | (0040,0002) in (0040,0100) | A single date `yyyyMMdd`, or a range `from-to`, `from-` or `-to`. It is compared with the order date on the server's local clock. |
| Patient ID | (0010,0020) | Prefix match. A trailing `*` is stripped. |
| Accession Number | (0008,0050) | Exact, case-insensitive; a trailing `*` matches the start. Empty or `*` matches any. |

**Which orders are listed.** Imaging orders of the interface's company whose status is *scheduled* or *arrived*, oldest first, at most 500. The list is read as the interface's employee and needs the radiology right.

**Return keys.** The same set is always returned, whatever the request asks for:

| Tag | Value |
|---|---|
| (0008,0005) Specific Character Set | `ISO_IR 192` (UTF-8) |
| (0008,0050) Accession Number | Accession, at most 16 characters |
| (0010,0020) Patient ID | File number, at most 64 characters |
| (0010,0010) Patient's Name | English name if recorded, else the local name; a single component, at most 64 characters |
| (0040,1001) Requested Procedure ID | Accession, at most 16 characters |
| (0032,1060) Requested Procedure Description | Exam name, at most 64 characters |
| (0040,1003) Requested Procedure Priority | `HIGH` (Stat or Urgent) or `ROUTINE` |
| (0020,000D) Study Instance UID | `2.25.<decimal of a name-based 128-bit hash of company + accession>`. It is the same on every query. |
| (0010,0030) Patient's Birth Date | `yyyyMMdd`, empty when not recorded |
| (0010,0040) Patient's Sex | `M`, `F`, `O` (recorded otherwise), empty when not recorded |
| (0008,0090) Referring Physician's Name | The ordering doctor's name, English where recorded; a single component, at most 64 characters; empty when not known |
| (0040,0100) SPS Sequence | Modality; Scheduled Station AE Title = **the calling AE of the requester**; SPS Start Date and Time (server local); SPS Description (exam); SPS ID (accession, at most 16 characters) |
| (0010,21C0) Pregnancy Status, (0010,21D0) Last Menstrual Date | Only when the hospital enables it, and only for female patients: `3` with the LMP, or `4` (unknown). `1` is never sent. |
| (0010,2110) Allergies, (0010,2000) Medical Alerts, (0010,1030) Patient's Weight, (0010,1020) Patient's Size | Only when the hospital enables it. Contrast allergies; up to 3 severe non-contrast allergies; weight 0.3–400 kg and height 0.2–2.5 m, within the vitals window (1–365 days, default 30) |

**Status codes**
- One `Pending` (0xFF00) response is sent per match, then `Success`.
- `0x0110` *processing failure*: the interface key no longer opens the interface, or an internal error occurred.
- *Identifier does not match SOP class*: the C-FIND names a SOP class other than MWL.

Not yet supported: Scheduled Performing Physician as a return key; matching keys other than those above.

The same list is also served over HTTPS (`GET …/worklist`) as JSON, or with `format=hl7` as one MLLP-framed `ORM^O01` per order.

Source: `HospitalDicomWorklist.cs` (`QueryOf`, `DateRange`, `Matches`, `Answer`, `StudyUid`, `Pregnancy`, `Safety`, `Lo`, `VitalsDays`, `OnCFindRequestAsync`); `HospitalInterfaceService.cs` (`WorklistAsync`); `HospitalInterfaceApiController.cs` (`Worklist`).

### 6.5 Storage (C-STORE SCP)

Each picture is filed through the same path as the HTTPS image upload.

**Matching the picture to an order**
- **Order.** The imaging order is found by Accession Number (0008,0050). It must be open: *scheduled*, *arrived*, *scanning* or *reporting*.
- **Patient.** Patient ID (0010,0020), if present, must be the order's file number.
- **Accession.** An accession named inside the file must be the order's own.
- **Duplicates.** The same SOP Instance UID sent again is filed once, and the resend is answered as filed.

**Routing by content**
- X-Ray Radiation Dose SR (`1.2.840.10008.5.1.4.1.1.88.67`) goes to the dose reader (§6.8).
- A Comprehensive or Enhanced SR holding an OB-GYN ultrasound report goes to the measurement reader (§6.8).
- Everything else is filed as an image or file on the order.

**Response status**

| Status | When |
|---|---|
| `0x0000` Success | Filed, or already filed |
| `0x0110` Processing failure | Refused. Error Comment (0000,0902) gives the reason in English, at most 64 characters. Typical reasons: interface not open, no accession, order not open, another patient, another accession, file not accepted, a missing right. |

Each picture writes a `DICOM` line in the message log. Its message ID is `<accession> <SOP Instance UID>`, cut to 60 characters. Size limit: 60 MiB per file, through the shared upload path.

Pictures sent by the hospital's own archive in answer to a C-MOVE (§6.9) arrive on this same port and are filed as earlier studies. Since the association check accepts only configured calling AEs, the archive must be listed under `Devices` with a key (derived from the code; not stated explicitly in it).

Source: `HospitalDicomStore.cs` (header comment, `OnCStoreRequestAsync`, `HospitalDicomStoreRules.Answer/Control`, `HospitalDicomStoreFiling.For`); `BL/Hospital/HospitalImagingInbound.cs` (`HospitalImagingInboundRules.Open/Refusal/DicomIds`); `HospitalRadImageService.cs` (`DicomMaxBytes`); `HospitalDicomRetrieve.cs` (header).

### 6.6 Modality Performed Procedure Step (N-CREATE and N-SET SCP)

**Attributes read**

| Attribute | Tag |
|---|---|
| Performed Procedure Step Status | (0040,0252): `IN PROGRESS`, `COMPLETED` or `DISCONTINUED` |
| Accession Number | Inside the Scheduled Step Attributes Sequence (0040,0270), else at top level |
| Patient ID | (0010,0020) |
| PPS Start Date and Time, PPS End Date and Time | (0040,0244/0245/0250/0251), local time |
| Performed Series Sequence | (0040,0340): the number of series; the image count is the total of Referenced Image Sequence items |
| PPS Discontinuation Reason Code Sequence | (0040,0281): Code Value and Code Meaning |

**N-CREATE**
- The status must be `IN PROGRESS`, otherwise `0x0106`.
- An accession is required, otherwise `0x0106`.
- The same SOP Instance UID already received gets `0x0111`.
- No order with that accession gets `0x0110`.
- If the step names a patient other than the order's, or the order is already *reporting* or *signed*, the step is kept as refused and answered `0x0110`.
- If the modality leaves the SOP Instance UID empty, the system creates one and returns it in Affected SOP Instance UID.

**N-SET**
- An unknown step gets `0x0112`.
- A step whose start was refused gets `0x0110`.
- An update from another calling AE than the one that started the step gets `0x0110`.
- A step already completed or discontinued gets `0xA710`.
- An unknown status gets `0x0106`.

**Moving the order** (only when the hospital enables it)
- An N-CREATE moves the order to *scanning*, and a scheduled order is first marked *arrived*. This happens only if the device's configured `Room` is a known imaging room, and only if the order is not waiting in another room.
- `COMPLETED` moves a scanning order that this step moved to *reporting*.
- `DISCONTINUED` returns it to *arrived*, when that option is enabled.
- A step that names no patient never moves an order.

Every message writes a `DICOM` log line.

Source: `BL/Hospital/HospitalDicomMpps.cs` (`HospitalDicomMppsRules.Read/State/When/Create/Set/RoomRefusal`, `HospitalRadMppsService.CreateAsync/SetAsync`, `HospitalDicomMppsFiling`); `HospitalDicomStore.cs` (`OnNCreateRequestAsync`, `OnNSetRequestAsync`, `Mpps`).

### 6.7 Storage Commitment Push Model (SCP)

**N-ACTION (the modality's request)**
- **SOP instance and action.** The request must name SOP Instance `1.2.840.10008.1.20.1.1` (otherwise `0x0112`) and Action Type 1 (otherwise `0x0123`).
- **Attributes read:**
  - Transaction UID (0008,1195), which is required (`0x0120` if missing);
  - Referenced SOP Sequence (0008,1199), each item's SOP Class UID and SOP Instance UID (at least one is required, `0x0120` if none);
  - optionally, Referenced Performed Procedure Step Sequence (0008,1111).
- **Validation.**
  - Every UID must be 1–64 characters of digits and single dots; otherwise `0x0106`.
  - More than 500 references gets `0x0213` (resource limitation), and the request is kept as refused.
- **Accepted requests.** An accepted request is answered Success at once and queued. The same Transaction UID from the same AE queues the request again.

**N-EVENT-REPORT (the answer)**
- **Delivery.** The answer is sent later, on a **new association**. The system is the requester, with the store AE title as calling AE. It connects to `CommitHost:CommitPort` with called AE `CommitAe` (or the device's calling AE when `CommitAe` is not set). This address is taken only from configuration, never from the request. A device with no `CommitHost` is never answered: its requests stay queued.
- **Event types.** Event Type 1 means every instance is committed. Event Type 2 means some failed: the Failed SOP Sequence carries a Failure Reason for each, as below.

| Failure Reason | When |
|---|---|
| `0x0112` | No such instance for this company, or the instance belongs to another order than the named MPPS step |
| `0x0119` | Class conflict |
| `0x0110` | Missing file, size mismatch, SHA-256 mismatch, or a header that does not match |

- **Commitment check.** An instance counts as committed when its file exists in the hospital's document store with the size and SHA-256 recorded at filing, and its header names the SOP Class and SOP Instance asked about.
- **Timing.**
  - The worker starts 30 s after start-up, then runs every 10 s, handling at most 20 requests per pass.
  - Connect timeout is 10 s, and response timeout is 30 s.
  - If the modality cannot be reached, retries follow `CommitRetryMinutes` (default `1,5,15`).
  - A non-success status from the modality is final.
- **Answering on the original association:** **Not yet supported**.

Source: `BL/Hospital/HospitalDicomCommit.cs` (`HospitalDicomCommitRules.Asked/Read/Refusal/Proof/FailureReason/Report/AfterSend/Answerable`, `HospitalRadCommitService.QueueAsync/RefuseAsync`, `HospitalDicomCommitClient.SendAsync`, `HospitalDicomCommitWorker`); `HospitalDicomStore.cs` (`OnNActionRequestAsync`); `HospitalDicomRetrieve.cs` (`RetrySchedule`).

### 6.8 Structured reports read

**X-Ray Radiation Dose SR** (`1.2.840.10008.5.1.4.1.1.88.67`)
- **Template detection.** A CT report is recognised by TID `10011` or by concept 113811. A projection X-ray report is recognised by TID `10001` or by concept 113702.
- **CT values read:** CTDIvol (113830, the maximum over all events) and DLP (113838, or the total 113813). Acquisition events use 113819.
- **Projection X-ray values read:** DAP total (113722, or the sum of 122130 per event under 113706), dose at the reference point (113725) and fluoroscopy time (113730). Per-plane containers are handled by Acquisition Plane (113764).
- **Units.** Only these UCUM units are accepted: `mGy`, `Gy`, `uGy`; `mGy.cm`, `Gy.cm`, `mGy.mm`; and the DAP units in the code's table. Any other unit causes a refusal.
- **Limits.** At most 2000 events, 200,000 content items and a nesting depth of 24.
- **Duplicates and amendments.**
  - The same SOP again is a resend: AA, and nothing changes.
  - A report that names the kept report as its predecessor (0040,A360) is an amendment and replaces it.
  - Any other second report for the order is kept but not applied.
- **Answers.** A report that cannot be applied is still kept and answered Success. A report with no order, a non-ionising order (MR or ultrasound), or no SOP Instance UID is answered `0x0110`.

**OB-GYN Ultrasound Procedure Report** (TID 5000, in Comprehensive SR `1.2.840.10008.5.1.4.1.1.88.33` or Enhanced SR `…88.22`)
- **Measurements read:**

| Code | Measurement |
|---|---|
| 11820-8 | BPD |
| 11984-2 | HC |
| 11979-2 | AC |
| 11963-6 | FL |
| 11957-8 | CRL |
| 11727-5 | Estimated fetal weight |
| 11888-5 | Composite ultrasound age |

- **Fetus identity.** The fetus ID is read from 11951-1 or 121030 (at most 16 characters, at most 8 fetuses). The number of fetuses is read from 55281-0 or 11878-6.
- **Not read.** The gestational age derived per biometry group (18185-9) is not read.
- **Rules.** The order must be an ultrasound order. Units must convert exactly, and values must lie within fetal ranges; otherwise the report is refused. Duplicates and amendments follow the dose report rules.

Source: `BL/Hospital/HospitalDicomDose.cs` (header, `HospitalDicomDoseRules` constants and `Read`, `HospitalRadDoseIntake.FileAsync`); `BL/Hospital/HospitalDicomMeasure.cs` (header, `HospitalDicomMeasureRules.SopClasses/Codes`, `IsOb`).

### 6.9 Archive query and retrieve (SCU)

- **C-FIND.** A Study Root, STUDY-level C-FIND keyed only on Patient ID (the file number). The return keys asked for are Study Instance UID, Study Date, Modalities in Study, Study Description, Accession Number and Number of Study Related Instances. At most 50 studies are listed. The timeout is `TimeoutSec` (1–10, default 8).
- **C-MOVE.** A C-MOVE of the whole study, with the destination AE set to the store port's AE title. Before moving, the study is checked again by C-FIND.
  - **Success**, or **Warning** with at least one instance completed, means done.
  - Anything else counts as a failure.
- **Retry.** Only an archive that cannot be reached is retried, following `RetryMinutes` (default `1,5,15`). A move may take `RetrieveMinutes` (default 10, maximum 60).
- **Filing.** A received picture is filed on the earlier study only if its Patient ID equals that study's file number.

Source: `HospitalDicomQuery.cs` (`HospitalDicomQueryRules`, `Request`); `HospitalDicomRetrieve.cs` (`HospitalDicomRetrieveRules.RetrySchedule/Outcome/FilingRefusal/Minutes`, `HospitalDicomRetrieveClient.MoveAsync`, `HospitalDicomRetrieveService`).

### 6.10 Dental and other non-DICOM imaging over HTTPS

`POST …/{code}/images?accession=<acc>&name=<file name>`, with the raw file as the body.
- **File types.** JPEG, PNG, WebP, DICOM or STL, recognised from the file's bytes.
- **Accession.** The accession comes from the query string, or from inside a DICOM file. A DICOM file's patient and accession must match the open order.
- **Size.** At most 60 MiB.
- **Response.** JSON `{ok:true, accession, image}`, or HTTP 422 with `{ok:false, accession, error}`.
- **Log.** Each upload writes one line in the message log (§2.5): `AA` "Picture filed", or `AR` with the reason, under the accession number.

Source: `HospitalInterfaceApiController.cs` (`Images`); `HospitalImagingInbound.cs` (`HospitalImagingInboundRules`).

---

## 7. Testing

### 7.1 Simulated devices

When the hospital creates an interface, it may mark it as *simulated*. Simulated devices write the messages a real device would. The kinds available are:
- bedside monitor;
- laboratory analyser;
- ECG cart;
- imaging device using the worklist;
- infusion pump and ventilator;
- Holter station;
- monitor alarm.

Their messages pass through the same receive path as real messages. They are always marked: the device name is `SIMULATED-…`, the control ID is `SIM-…`, and the log channel is `SIM`.

Source: `BL/Hospital/HospitalDeviceSimulator.cs` (`HospitalSimulatedKind`, `DevicePrefix`, `ControlPrefix`, `NotSimulable`); `HospitalInterfaceService.cs` (`CreateAsync`, `IsSimulated`).

### 7.2 "Test a message" tool (Interfaces screen)

A manager pastes a device message, of at most 20,000 characters, against one interface. The tool shows:
- the device, the control ID, and the order or patient the message would be filed on (or why not);
- each OBX line: the field it fills, or the problem (*not recognised*, *not final*, *unit differs*, *unit not read*, *outside the device's range*).

**Nothing is saved.** The tool uses the same per-line rules as the live import.

| Interface kind | Content the tool accepts |
|---|---|
| LabResults | HL7 ORU^R01, ASTM (its first order), POCT1-A (its first patient test) |
| CardioResults, NerveResults | HL7 ORU^R01 |
| VitalSigns | HL7 ORU^R01 vital-sign sets |
| TherapyDevices | HL7 ORU^R01 pump and ventilator readings: each line by the therapy import's parameter, unit and range rules; placed by bed and file number as a monitor's set is |
| ImagingWorklist | Not supported (**Not yet supported**) |

OUL^R22, ORU^R40 alarms, waveforms and QBP queries cannot be tested with the tool (**Not yet supported**).

Source: `HospitalHl7Tester.cs` (`HospitalHl7TesterRules.Takes/RawRefusal/MaxLength/TherapyLines`, `HospitalHl7TesterService.TestAsync`); `HospitalController.Interfaces.cs` (`InterfaceTest`).

### 7.3 Message log and interface health

**Health of each interface.** For each results interface (lab, ECG, nerve, vitals), each pump or ventilator interface (`TherapyDevices`) and each imaging interface (`ImagingWorklist`: DICOM messages and picture uploads), the Interfaces screen shows:
- the time of the last message;
- today's counts of AA, AE and AR, counted from the ward's midnight;
- the last problem (the latest non-AA line, with what the device was told);
- a state:

| State | Meaning |
|---|---|
| **Off** | The interface is switched off |
| **Silent** | The silence alarm is set, and nothing arrived within it |
| **Waiting** | Nothing has arrived yet |
| **Failing** | Every message today was refused |
| **Working** | Otherwise |

The silence alarm is set per interface to 1–720 hours; 0 switches it off. On an imaging interface, worklist reads are not logged, so a broker that only reads the worklist counts as silent; set the alarm only where the interface also receives images or DICOM messages. `ClinicalRead` interfaces have no health line.

**Listener health.** For each configured listening port, the screen shows:
- whether the port is open, with the reason if it is not: *port in use*, *address not on this server*, *no permission*, *could not be opened* or *not started*;
- since when;
- the bind address and port;
- the last message and its ACK;
- a *quiet* flag, raised when nothing arrived within the interface's silence hours, or within 24 h by default.

**Dialled links.** These show *connected* or one of the following:
- *not connected yet*;
- *the device closed the connection*;
- *no answer within 10 s*;
- *the device refused the connection*;
- *the host has no address*;
- *the host is not a private address and AllowPublic is off*;
- *the connection failed*.

The state is held in memory for the single application instance.

**Order counters.** Orders waiting for an analyser, and orders that are stuck (6 tries used), are counted per interface.

Source: `HospitalInterfaceService.cs` (`HospitalInterfaceHealthRules.State/QuietRefusal`, `HealthAsync`, `SetQuietAsync`, `OutboxCountsAsync`); `BL/Hospital/HospitalListenerHealth.cs` (`ReadAsync`, `IsQuiet`, `SpanOf`, `DefaultQuietHours`); `HospitalMllpListener.cs` (`HospitalListenState`, `HospitalDialState`); `HospitalController.Interfaces.cs` (`Interfaces`).

### 7.4 Development test receiver

**Development builds only.** In a development process only, an MLLP receiver listens on `127.0.0.1`, port `Hospital:TestExchange:MllpPort` (default **2576**; `0` closes it).
- It answers every frame AA and keeps the last 200 frames in memory. It files nothing.
- If a real device listener is configured on the same port, the test receiver steps aside.
- It is a stand-in for outbound receivers, not a device endpoint.

Source: `BL/Hospital/HospitalTestExchange.cs` (header, `MllpPort`, `TakenByDevice`, `Ack`).

---

## 8. Not yet supported

Gaps found in the code, as a vendor might expect them:

1. TLS on MLLP, ASTM, POCT1-A and DICOM links (§1.3, §6.1). Over HTTPS, whether TLS is enforced is **Not specified in code**.
2. ASTM and POCT1-A messages over the HTTPS API (§2.1).
3. HL7 host query (QBP^Q11) and order download over HTTPS (§2.1).
4. (Closed in p146: MSH-18 is honoured for ISO 8859 parts 1-9 and 15, over MLLP and over the HTTPS HL7 endpoints alike, §2.2.)
5. (Closed in p147: the ACK repeats the sender's MSH-3/MSH-4 and HL7 version, §2.4.)
6. (Closed in p140: an ORU^R01 with several orders is filed order by order, §3.1.)
7. Retrying query-driven orders (OML^O33 after QBP); the analyser must ask again (§3.3).
8. POCT1-A `DST.R01` status handling, directives and operator lists; using the observation time as the result time (§3.6).
9. (Closed: duplicate detection by control ID for ECG, Holter and nerve messages in p139, and their OBX-11 status in p141, §4.1.)
10. Receiving DICOM ECG waveforms on a device channel; today it is staff upload only (§4.1).
11. TLS on the infusion-pump gateway (§5.5). (The private-address restriction was added in p144.)
12. Sending anything back to monitors or ventilators (alarm acknowledgement, control) (§5.2, §5.4).
13. DICOM transfer syntaxes other than those listed: Big Endian, Deflate, video, JPEG-LS near-lossless (§6.3).
14. MWL matching keys other than Modality, SPS Start Date, Patient ID and Accession Number; returning only the attributes the request asks for; the Scheduled Performing Physician in worklist answers (§6.4). (Accession matching, Birth Date, Sex and Referring Physician added in p149.)
15. Storage Commitment N-EVENT-REPORT on the original association (§6.7).
16. Adding a DICOM store device without restarting the application (§6.2).
17. The "Test a message" tool for ImagingWorklist interfaces, and for OUL^R22, ORU^R40, waveform and QBP messages (§7.2). (TherapyDevices added in p148.)
18. (Closed in p143: the health line and silence alarm cover TherapyDevices and ImagingWorklist interfaces, §7.3.)
19. (Closed in p142 for HTTPS image uploads. Worklist reads are deliberately not logged, §2.5.)

---

## Appendix A. Configuration keys and defaults

All keys live in the hospital system's server configuration and are set by the hospital. No values are given here.

| Key | Type | Default in code | Notes |
|---|---|---|---|
| `Hospital:Mllp:Listeners` | List | Empty (no port opens) | One entry per link |
| `…:Listeners:N:Port` | int | None (required, 1–65535) | Listen port, or the device's port in Connect mode |
| `…:Listeners:N:Bind` | IP | `127.0.0.1` | Listen only. Must be an IP literal. |
| `…:Listeners:N:Interface` | string | Empty (required) | Interface code |
| `…:Listeners:N:Key` | string | Empty (required) | `<interface-key>` |
| `…:Listeners:N:AllowedClients` | IP list | Empty (any client) | Listen only |
| `…:Listeners:N:Protocol` | `HL7` \| `ASTM` \| `POCT1A` | `HL7` | ASTM and POCT1A need a LabResults interface |
| `…:Listeners:N:Mode` | `Listen` \| `Connect` | `Listen` | |
| `…:Listeners:N:Host` | host or IP | Empty | Required for Connect |
| `…:Listeners:N:AllowPublic` | bool | `false` | Connect only |
| `Hospital:Dicom:Worklist:Port` | int | None (required) | Section absent: no port opens |
| `Hospital:Dicom:Worklist:Bind` | IP | `127.0.0.1` | |
| `Hospital:Dicom:Worklist:AeTitle` | 1–16 characters | `<system-AE>` | |
| `Hospital:Dicom:Worklist:Interface` / `:Key` | string | Empty (required) | ImagingWorklist interface |
| `Hospital:Dicom:Worklist:AllowedCallingAEs` | list | Empty (any) | |
| `Hospital:Dicom:Store:Port` | int | None (required) | Section absent, or no devices: no port opens |
| `Hospital:Dicom:Store:Bind` | IP | `127.0.0.1` | |
| `Hospital:Dicom:Store:AeTitle` | 1–16 characters | `<system-AE>` | Also the calling AE for N-EVENT-REPORT and the C-MOVE destination |
| `Hospital:Dicom:Store:Devices:N:CallingAe` | 1–16 characters | — (required, unique) | |
| `…:Devices:N:Interface` / `:Key` | string | — (required) | ImagingWorklist interface |
| `…:Devices:N:Room` | ≤ 20 characters | None | Imaging room code for MPPS moves |
| `…:Devices:N:CommitHost` / `:CommitPort` | host, int | None | Address for storage commitment answers |
| `…:Devices:N:CommitAe` | 1–16 characters | The device's `CallingAe` | |
| `Hospital:Dicom:Store:CommitRetryMinutes` | CSV of minutes | `1,5,15` | `0` or `none` means no retry; each value 1–1440; at most 10 values |
| `Hospital:Dicom:Query:Host` / `:Port` | host, int | Empty (archive not used) | |
| `Hospital:Dicom:Query:CalledAe` | 1–16 characters | Empty (required if Host is set) | |
| `Hospital:Dicom:Query:CallingAe` | 1–16 characters | `<system-AE>` | |
| `Hospital:Dicom:Query:TimeoutSec` | 1–10 | `8` | |
| `Hospital:Dicom:Query:RepeatDays` | 1–365 | `30` | |
| `Hospital:Dicom:Query:RetryMinutes` | CSV | `1,5,15` | As for `CommitRetryMinutes` |
| `Hospital:Dicom:Query:RetrieveMinutes` | 1–60 | `10` | |
| `Hospital:Alarms:EscalateSeconds` | int | `30` (minimum 15) | Alarm escalation sweep interval |
| `Hospital:Outbound:IntervalSeconds` | int | `60` (minimum 30) | Outbound HL7 feeds; not device-facing |
| `Hospital:TestExchange:MllpPort` | int | `2576` | Development only; `0` closes it |

Fixed values in the code (not configurable):

| Value | Setting |
|---|---|
| MLLP frame size | 1,000,000 bytes |
| MLLP idle timeout | 5 minutes |
| Accepted MLLP connections | 16 |
| Dial-out connect timeout | 10 s |
| Dial-out backoff | 5 to 60 s |
| ORL wait | 30 s |
| Order poll interval | 10 s |
| Order push tries | 6 |
| Orders per query | 50 |
| ASTM timers | 15, 10 and 20 s; 6 tries |
| POCT document size | 1 MiB |
| Commitment worker | starts after 30 s, runs every 10 s, 20 per pass |
| Commitment answer timeouts | 10 s connect, 30 s response |
| References per commitment request | 500 |
| Pump gateway send timeout | 15 s |

Source: the options classes and `Read`/`Validate` methods cited in §1.2, §2.2, §6; `HospitalDeviceAlarms.cs` (`HospitalDeviceAlarmEscalatorService.ExecuteAsync`); `HospitalTestExchange.cs` (`MllpPort`, `HospitalOutboundSenderService.ExecuteAsync`); `HospitalDicomRetrieve.cs` (`RetrySchedule`, `Minutes`); `HospitalDicomQuery.cs` (`Validate`).
