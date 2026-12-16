ID = 'ch22'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الثاني والعشرون', 'CHAPTER TWENTY-TWO', 'Chapter 22'
AR_TITLE, EN_TITLE = 'الحالة الثانية: صرف الوصفة من الصيدلية', 'Case two: dispensing the prescription'
AR_TOC, EN_TOC = 'الحالة الثانية: صرف الوصفة', 'Case two: dispensing'
AR_RUN, EN_RUN = 'الفصل الثاني والعشرون · صرف الوصفة', 'Chapter 22 · Dispensing'
AR_PATH = 'الطريق: <b>الصيدلية ← قائمة الصرف</b>، ثم الوصفة'
EN_PATH = 'The way: <b>Pharmacy › Dispensing queue</b>, then the prescription'
AR = '''
  <p class="open"><span class="w">حين</span> وقّع الطبيب زيارة المتابعة وصلت الوصفة إلى الصيدلية من غير أن يحملها أحد: تظهر في <b>قائمة الصرف</b> باسم المريض ورقم الوصفة <span class="ltr">RX-000020</span>، ومصدرها «عيادات خارجية»، وأولويتها «عادي»، ووقت المراجعة المستهدف لها أربع ساعات. فإذا تجاوزت الوصفة وقتها احمرّ صفها وكُتب عليه «متأخر»، وفي أعلى الصفحة عدد الوصفات المنتظرة والمتأخرة، ومتوسط زمن الصرف اليوم، والدفعات القريبة من الانتهاء.</p>
  <figure><img src="img/60-case2-rx-queue.png" alt=""><figcaption><span class="fn">الشكل 59</span>قائمة الصرف: كل وصفة وقّعها الطبيب، بأولويتها ووقت مراجعتها ومصدرها وطبيبها وحالتها، والمتأخر منها بالأحمر.</figcaption></figure>
  <p>ويُصرف الدواء في ثلاث خطوات، تظهر في رأس الوصفة كما تظهر خطوات الأشعة، وفوقها زر «الخطوة التالية» يدل على ما بقي.</p>
  <h3>الخطوة الأولى: مراجعة الصيدلي</h3>
  <p>يرى الصيدلي <b>الصورة السريرية</b> التي تزن بها المراجعة: العمر والجنس، والوزن، ووظيفة الكلى (eGFR)، والحساسية. ويُنبّه النظام في كل سطر إلى ما يجده: حساسية من الدواء أو من عائلته، أو دواءين متداخلين، أو دواء مكرر، أو دواء خارج دليل المستشفى، أو دواء عالي الخطورة، أو دواء يشتبه اسمه بغيره. فإذا وجد الصيدلي مشكلة سجّلها في <b>تدخلات الصيدلي</b> وأبلغ بها الطبيب، أو ضغط <b>رفض الروشتة</b> وذكر السبب. وفي حالتنا لا حساسية ولا تداخل، فكتب الصيدلي ملاحظته وضغط <b>اعتماد الوصفة بعد المراجعة</b>، فسُجّل اسمه ووقت الاعتماد.</p>
  <figure><img src="img/61-case2-rx-review.png" alt=""><figcaption><span class="fn">الشكل 60</span>مراجعة الصيدلي: خطوات الصرف الثلاث، والصورة السريرية، والأولوية، وملاحظة الصيدلي قبل الاعتماد.</figcaption></figure>
  <h3>الخطوة الثانية: مسح العبوات</h3>
  <p>يظهر لكل دواء الصنف الذي يقابله في المخزون، والكمية بالعبوات، والدفعة التي ستُصرف وتاريخ انتهائها، والرصيد في مستودع الصيدلية، والمبلغ. والدفعة المختارة هي الأقرب انتهاءً، فلا يبقى في الرف دواء قديم يفسد. ويمسح الصيدلي الرمز الشريطي لكل عبوة، فإذا لم يطابق الرمز الصنف رُفض المسح، وإلا زاد العدّاد حتى صار «أدوية ممسوحة: 2 / 2».</p>
  <h3>الخطوة الثالثة: الصرف والتحميل على الفاتورة</h3>
  <p>يظهر أسفل الخطوات ما يدفعه المريض. والمريض مؤمَّن عليه، فالمعروض حصته هو كما ستقسمها الفاتورة: خصم العقد، ثم نسبة التحمل، وبجانبها ثمن الأدوية كاملًا، وأن التأمين يتحمل الباقي على الفاتورة. أما المريض الذي يدفع بنفسه فيرى الثمن كاملًا. ثم يُضغط <b>الصرف والتحميل على الفاتورة</b>، ويسأل النظام: «صرف الروشتة RX-000020 للمريض سالم مبارك الرشيدي اختبار؟ سيُخصم المخزون من مستودع الصيدلية وتُضاف الأصناف على الفاتورة.» فإذا أكد الصيدلي:</p>
  <ul>
    <li>خرجت عبوة من كل دواء من مستودع الصيدلية، من الدفعة الأقرب انتهاءً، ورُحّل لكل حركة قيد بتكلفتها.</li>
    <li>أُضيف سطر لكل دواء على فاتورة الزيارة، بسعر قائمة الأسعار التي عليها الفاتورة.</li>
    <li>صارت حالة الوصفة «صُرفت» باسم الصيدلي ووقت الصرف، وظهر رابط <b>فتح الفاتورة</b>، وصار ممكنًا طباعة الملصقات.</li>
  </ul>
  <figure><img src="img/62-case2-rx-dispensed.png" alt=""><figcaption><span class="fn">الشكل 61</span>بعد الصرف: الدواءان بدفعتيهما وتاريخ انتهائهما، وحصة المريض وبجانبها ثمن الأدوية، وأن التأمين يتحمل الباقي.</figcaption></figure>
  <p>ثم تظهر نافذة الرحلة. فالصرف أضاف على الفاتورة مبلغًا جديدًا يخص المريض جزء منه، لذلك صارت الخطوة التالية <b>تحصيل المبلغ عند الشباك</b> مرة أخرى قبل إغلاق الزيارة.</p>
  <figure><img src="img/63-case2-rx-journey.png" alt=""><figcaption><span class="fn">الشكل 62</span>رحلة المريض بعد الصرف: تمت خطوة الصيدلية، والخطوة التالية تحصيل المبلغ عند الشباك في الاستقبال.</figcaption></figure>
  <p>وتُظهر الفاتورة أثر الصرف: صار إجماليها 24.500 دينار، فيها الكشف وسطرا الدواءين. ويُقسم كل دواء كما يُقسم الكشف: أموكسيسيلين/كلافولانيك ثمنه 3.750، على التأمين منه 3.207 وعلى المريض 0.356، وباراسيتامول ثمنه 0.750، على التأمين 0.641 وعلى المريض 0.072. ولأن المريض دفع حصته من الكشف من قبل، بقي عليه 0.428 فقط، وهي حصته من الدواءين. وفي أسفل الفاتورة معاينة القيد الذي سيُرحَّل عند إغلاقها.</p>
  <figure><img src="img/64-case2-bill-medicines.png" alt=""><figcaption><span class="fn">الشكل 63</span>فاتورة زيارة المتابعة بعد الصرف: الإجمالي، وحصة التأمين، وحصة المريض، والمتبقي عليه، وسطرا الدواءين مقسومين بين الجهتين.</figcaption></figure>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>الوصفة</dt><dd><span class="ltr">RX-000020</span> · عيادات خارجية · عادي</dd>
    <dt>ملاحظة الصيدلي</dt><dd>لا حساسية معروفة، ولا تداخل بين الدواءين</dd>
    <dt>أموكسيسيلين/كلافولانيك ١ جم</dt><dd>عبوة واحدة · الدفعة <span class="ltr">AUGM-2708</span> · تنتهي 2027-08 · 3.750 د.ك</dd>
    <dt>باراسيتامول ٥٠٠ ملغ</dt><dd>عبوة واحدة · الدفعة <span class="ltr">PARA-2709</span> · تنتهي 2027-08 · 0.750 د.ك</dd>
    <dt>المستودع</dt><dd><span class="ltr">WH-PH</span> · صيدلية المستشفى</dd>
    <dt>المتبقي على المريض</dt><dd>0.428 د.ك على <span class="ltr">BILL-000099</span></dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">When</span> the doctor signed the follow-up visit, the prescription reached the pharmacy without anyone carrying it. It appears in the <b>Dispensing queue</b> with the patient's name and the prescription number <span class="ltr">RX-000020</span>, from Outpatient, at Routine priority, with a review target of four hours. A prescription past its target turns red and is marked late. At the top of the page are the prescriptions waiting and late, today's average dispensing time, and the batches near expiry.</p>
  <figure><img src="img/en/60-case2-rx-queue.png" alt=""><figcaption><span class="fn">Figure 59.</span>The dispensing queue: every prescription a doctor signed, with its priority, review time, source, doctor and status; the late ones in red.</figcaption></figure>
  <p>A prescription is dispensed in three steps, shown at its head the way a radiology exam's steps are, with a "Next step" button above them pointing at what is left.</p>
  <h3>Step one: the pharmacist's review</h3>
  <p>The pharmacist sees the <b>Clinical picture</b> the review weighs: age and sex, weight, kidney function (eGFR) and allergies. Each line carries whatever the system finds: an allergy to the drug or its family, two drugs that interact, a duplicate, a drug outside the hospital's formulary, a high-alert drug, or a drug whose name looks or sounds like another. A pharmacist who finds a problem records it under <b>Pharmacist interventions</b> and tells the doctor, or presses <b>Refuse the prescription</b> and gives the reason. Here there is no allergy and no interaction, so the pharmacist wrote a note and pressed <b>Approve the prescription</b>; their name and the time are recorded.</p>
  <figure><img src="img/en/61-case2-rx-review.png" alt=""><figcaption><span class="fn">Figure 60.</span>The pharmacist's review: the three dispensing steps, the clinical picture, the priority, and the pharmacist's note before approval. (The Arabic screen.)</figcaption></figure>
  <h3>Step two: scan the packs</h3>
  <p>Each drug shows the stock item it maps to, the quantity in packs, the batch that will be given and its expiry, the balance in the pharmacy store, and the amount. The batch chosen is the one nearest expiry, so old stock does not go off on the shelf. The pharmacist scans each pack's barcode. A code that does not match the item is refused; otherwise the counter rises until it reads "medicines scanned: 2 / 2".</p>
  <h3>Step three: dispense and charge</h3>
  <p>Below the steps is what the patient pays. This patient is insured, so the amount shown is their own share, split the way the bill will split it (the contract discount, then the copay), with the full price of the medicines beside it and a note that the insurer pays the rest on the bill. A self-pay patient sees the full price. Pressing <b>Dispense and charge</b> asks: "Dispense RX-000020 to Salem Mubarak Alrashidi Test? The stock leaves the pharmacy store and the items are charged on the bill." Once the pharmacist confirms:</p>
  <ul>
    <li>one pack of each drug leaves the pharmacy store, from the batch nearest expiry, and each movement posts an entry at its cost;</li>
    <li>a line for each drug goes on the visit's bill, at the price of the bill's price list;</li>
    <li>the prescription becomes "Dispensed" with the pharmacist's name and time, an <b>Open the bill</b> link appears, and the labels can be printed.</li>
  </ul>
  <figure><img src="img/en/62-case2-rx-dispensed.png" alt=""><figcaption><span class="fn">Figure 61.</span>After dispensing: the two drugs with their batches and expiry dates, the patient's share with the price of the medicines beside it, and the insurer paying the rest.</figcaption></figure>
  <p>Then the journey window appears. Dispensing added a new amount to the bill, part of it the patient's, so the next step is <b>Collect at the counter</b> once more before the visit closes.</p>
  <figure><img src="img/en/63-case2-rx-journey.png" alt=""><figcaption><span class="fn">Figure 62.</span>The patient's journey after dispensing: the pharmacy step is done, and the next is collecting at the front-desk counter.</figcaption></figure>
  <p>The bill shows what the dispense did. It now totals 24.500 KWD: the consultation and the two drug lines. Each drug is split the way the consultation is: amoxicillin/clavulanic acid costs 3.750, of which the insurer pays 3.207 and the patient 0.356; paracetamol costs 0.750, the insurer 0.641 and the patient 0.072. The patient already paid their share of the consultation, so only 0.428 is left: their share of the two drugs. At the foot of the bill is a preview of the entry that posts when it closes.</p>
  <figure><img src="img/en/64-case2-bill-medicines.png" alt=""><figcaption><span class="fn">Figure 63.</span>The follow-up visit's bill after dispensing: the total, the insurer's share, the patient's share, what is left on the patient, and the two drug lines split between the two.</figcaption></figure>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>Prescription</dt><dd><span class="ltr">RX-000020</span> · Outpatient · Routine</dd>
    <dt>Pharmacist's note</dt><dd>No known allergy, and no interaction between the two drugs</dd>
    <dt>Amoxicillin/clavulanic 1 g</dt><dd>1 pack · batch <span class="ltr">AUGM-2708</span> · expires 2027-08 · 3.750 KWD</dd>
    <dt>Paracetamol 500 mg</dt><dd>1 pack · batch <span class="ltr">PARA-2709</span> · expires 2027-08 · 0.750 KWD</dd>
    <dt>Store</dt><dd><span class="ltr">WH-PH</span> · Hospital pharmacy</dd>
    <dt>Left on the patient</dt><dd>0.428 KWD on <span class="ltr">BILL-000099</span></dd>
  </dl></aside>
'''
