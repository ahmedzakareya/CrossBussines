ID = 'ch24'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الرابع والعشرون', 'CHAPTER TWENTY-FOUR', 'Chapter 24'
AR_TITLE, EN_TITLE = 'الحالة الثانية: رد التأمين وسداده والمرفوضات', 'Case two: the insurer’s answer, its payment and the rejections'
AR_TOC, EN_TOC = 'الحالة الثانية: رد التأمين وسداده', 'Case two: the insurer’s answer'
AR_RUN, EN_RUN = 'الفصل الرابع والعشرون · رد التأمين', 'Chapter 24 · The insurer’s answer'
AR_PATH = 'الطريق: <b>المالية والتأمين ← الموافقات والمطالبات</b>، ثم الدفعة، ثم تبويب <b>المرفوضة</b>'
EN_PATH = 'The way: <b>Finance &amp; insurance › Approvals &amp; claims</b>, the batch, then the <b>Rejections</b> tab'
AR = '''
  <p class="open"><span class="w">بعد</span> رفع الدفعة ترد شركة التأمين على كل بند فيها: تقبله بمبلغه أو بأقل منه، أو ترفضه برمز وسبب، ثم تسدد ما قبلته بتحويل له مرجع. وفي هذا الفصل يُسجَّل رد مجموعة الخليج للتأمين على دفعة ديسمبر، وسدادها، ثم يُعاد رفع البند المرفوض بمبرراته. وإذا وصل الرد ملفًا من الجهة حُمّل كله من <b>تحميل رد الجهة الضامنة</b>؛ أما هنا فيُسجَّل بندًا بندًا.</p>
  <h3>قبول البنود</h3>
  <p>في صفحة الدفعة أمام كل بند «بانتظار الجهة» زرّان: <b>مقبول</b> و<b>مرفوض</b>. فإذا ضُغط «مقبول» سأل النظام عن المبلغ الذي تدفعه الجهة، وقد ملأه بالمطالَب به، فإن قبلت الجهة أقل منه كُتب ما قبلته. وقبلت الجهة هنا ستة بنود بمبالغها كاملة: الكشفين، والتحليلين، والأشعة، والمضاد الحيوي.</p>
  <figure><img src="img/71-case2-claim-accept.png" alt=""><figcaption><span class="fn">الشكل 70</span>قبول بند: المبلغ الذي تدفعه الجهة، وقد مُلئ بالمطالَب به.</figcaption></figure>
  <h3>رفض بند</h3>
  <p>ورفضت الجهة الباراسيتامول. فيُضغط «مرفوض»، ويسأل النظام عن رمز الرفض كما كتبته الجهة، وهو هنا 96 (بند غير مشمول)، ثم عن سببها: «الباراسيتامول يُصرف دون وصفة، ولا يغطيه العقد في العيادات الخارجية». فيصير البند «مرفوضًا»، ويُرحَّل قيد الرفض: يُخصم مبلغه 0.641 من ذمم شركات التأمين، ويُقيَّد على حساب المطالبات المرفوضة، فلا يبقى في الدفاتر دين لن يُسدَّد.</p>
  <figure><img src="img/72-case2-claim-reject.png" alt=""><figcaption><span class="fn">الشكل 71</span>رفض بند: بعد رمز الرفض يُكتب سبب الجهة كما ورد في ردها.</figcaption></figure>
  <h3>سداد الجهة</h3>
  <p>ثم يُضغط <b>تسجيل سداد الجهة</b>، فيذكر النظام ما بقي عليها: «تبقّى على مجموعة الخليج للتأمين مبلغ 57.072 د.ك في هذه الدفعة: أدخل المبلغ المسدَّد»، ثم يطلب مرجع السداد. فسددت الجهة المبلغ كاملًا بالمرجع <span class="ltr">GIG-RA-202612-001</span>، ورُحّل قيد السداد: يُقيَّد المبلغ على حساب البنك، ويُخصم من ذمم شركات التأمين. ويقبل النظام السداد الجزئي أيضًا، فيبقى الباقي على الجهة حتى تسدده.</p>
  <figure><img src="img/73-case2-claim-remit.png" alt=""><figcaption><span class="fn">الشكل 72</span>تسجيل سداد الجهة: المبلغ، ثم مرجع السداد.</figcaption></figure>
  <p>فصارت الدفعة «مسددة جزئيًا»، لأن بندًا منها رُفض: المطالَب به 57.713، والمقبول 57.072، والمرفوض 0.641. وفي <b>حساب الجهة الدافعة</b> كل ما رُحّل على الدفعة: الرفض بمبلغه، والسداد بمرجعه، والمتبقي على الجهة صفر.</p>
  <figure><img src="img/74-case2-batch-paid.png" alt=""><figcaption><span class="fn">الشكل 73</span>الدفعة بعد الرد والسداد: المقبول والمرفوض، وحساب الجهة الدافعة بالرفض والسداد، والمتبقي على الجهة صفر.</figcaption></figure>
  <h3>المرفوضات وإعادة الرفع</h3>
  <p>يجمع تبويب <b>المرفوضة</b> في صفحة الموافقات والمطالبات كل بند رفضته أي جهة: المريض، والدفعة، والبند، ورمز الرفض وسببه، والمبلغ. وفي أعلى الصفحة نسبة الرفض هذا الشهر بجانب الهدف، وهو أقل من 5%. ومن <b>قائمة عمل المرفوضات</b> يتابع الموظف كل رفض حتى يُحسم. والبند الذي أُعيد رفعه يخرج من هذه القائمة، فلا يبقى فيها إلا ما ينتظر قرارًا.</p>
  <figure><img src="img/75-case2-rejections.png" alt=""><figcaption><span class="fn">الشكل 74</span>المرفوضات بعد إعادة رفع الباراسيتامول: بقي فيها ما ينتظر قرارًا، كل بند برمز رفضه وسببه ومبلغه وزر إعادة الرفع.</figcaption></figure>
  <p>والباراسيتامول وصفه الطبيب لخفض حرارة المريض ضمن علاج الالتهاب الرئوي، فهو جزء من خطة العلاج لا شراء دون وصفة. لذلك يُضغط <b>إعادة الرفع</b> أمام البند، ويطلب النظام المبررات التي ستقرؤها الجهة، فتُكتب. فيدخل البند في مسودة دفعة هذا الشهر التالية <span class="ltr">CLB-202612-GIG-02</span>، ومعه مبرراته، ويُرفع معها. ولا يعدّه فحص المطالبات تكرارًا للبند الأول، لأنه إعادة رفع له لا مطالبة ثانية بالخدمة نفسها.</p>
  <figure><img src="img/76-case2-resubmitted.png" alt=""><figcaption><span class="fn">الشكل 75</span>البند المرفوض بعد إعادة رفعه: في مسودة الدفعة التالية، ومعه مبررات الطبيب.</figcaption></figure>
  <p>وبهذا تمت الحالة الثانية: مريض مؤمَّن عليه دخل العيادة، وأُجريت له تحاليل وأشعة، وراجع الطبيب النتائج، وعاد في زيارة متابعة بوصفة، وصُرف دواؤه، ودفع حصته عند الشباك، وأُغلقت فاتورتاه، وطولب التأمين بحصته فسددها، وأُعيد رفع ما رُفض منها.</p>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>المقبول</dt><dd>6 بنود · 57.072 د.ك</dd>
    <dt>المرفوض</dt><dd>باراسيتامول · الرمز 96 · 0.641 د.ك</dd>
    <dt>السداد</dt><dd>57.072 د.ك · المرجع <span class="ltr">GIG-RA-202612-001</span></dd>
    <dt>إعادة الرفع</dt><dd>في الدفعة <span class="ltr">CLB-202612-GIG-02</span> · 0.641 د.ك</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">Once</span> a batch is submitted, the insurer answers every line in it: it accepts a line in full or for less, or rejects it with a code and a reason, then pays what it accepted by a transfer with a reference. In this chapter Gulf Insurance Group's answer to the December batch is recorded, then its payment, then the rejected line is resubmitted with its justification. An answer that arrives as a file from the payer is loaded whole through <b>Load the payer's answer</b>; here it is recorded line by line.</p>
  <h3>Accepting lines</h3>
  <p>On the batch page, each line awaiting the payer has two buttons: <b>Accepted</b> and <b>Rejected</b>. Pressing Accepted asks for the amount the payer pays, filled with the amount claimed; if the payer accepted less, that is entered instead. Here the payer accepted six lines in full: the two consultations, the two tests, the X-ray and the antibiotic.</p>
  <figure><img src="img/en/71-case2-claim-accept.png" alt=""><figcaption><span class="fn">Figure 70.</span>Accepting a line: the amount the payer pays, filled with the amount claimed. (The Arabic screen.)</figcaption></figure>
  <h3>Rejecting a line</h3>
  <p>The payer rejected the paracetamol. Pressing Rejected asks for the payer's rejection code, here 96 (non-covered charge), then its reason: "Paracetamol is sold without a prescription and the contract does not cover it in outpatient clinics." The line becomes Rejected and the rejection posts: its 0.641 leaves insurer receivables and is charged to rejected insurance claims, so the books carry no debt that will not be paid.</p>
  <figure><img src="img/en/72-case2-claim-reject.png" alt=""><figcaption><span class="fn">Figure 71.</span>Rejecting a line: after the rejection code, the payer's reason as its answer gives it. (The Arabic screen.)</figcaption></figure>
  <h3>The payer's payment</h3>
  <p>Then <b>Record payer payment</b> is pressed. The system states what is left on the payer ("Gulf Insurance Group still owes 57.072 KWD on this batch: enter the amount it paid"), then asks for the payment reference. The payer paid in full under reference <span class="ltr">GIG-RA-202612-001</span>, and the payment posts: the bank is debited and insurer receivables credited. A part payment is accepted too, and the rest stays on the payer until it pays.</p>
  <figure><img src="img/en/73-case2-claim-remit.png" alt=""><figcaption><span class="fn">Figure 72.</span>Recording the payer's payment: the amount, then the payment reference. (The Arabic screen.)</figcaption></figure>
  <p>The batch is now "Part paid", because one of its lines was rejected: 57.713 claimed, 57.072 accepted, 0.641 rejected. The <b>Payer ledger</b> lists everything posted against the batch: the rejection with its amount, the payment with its reference, and nothing left on the payer.</p>
  <figure><img src="img/en/74-case2-batch-paid.png" alt=""><figcaption><span class="fn">Figure 73.</span>The batch after the answer and the payment: accepted and rejected, the payer ledger with the rejection and the payment, and nothing left on the payer.</figcaption></figure>
  <h3>Rejections and resubmission</h3>
  <p>The <b>Rejections</b> tab of Approvals &amp; claims gathers every line any payer rejected: the patient, the batch, the line, the rejection code and reason, and the amount. At the top of the page is this month's rejection rate beside its target, under 5%. From the <b>Denial work-queue</b> a clerk follows each rejection until it is settled. A line once resubmitted leaves this list, so only what still awaits a decision stays in it.</p>
  <figure><img src="img/en/75-case2-rejections.png" alt=""><figcaption><span class="fn">Figure 74.</span>Rejections after the paracetamol was resubmitted: what still awaits a decision, each line with its code, reason, amount and a resubmit button.</figcaption></figure>
  <p>The doctor prescribed the paracetamol to bring down the patient's fever as part of treating the pneumonia, so it belongs to the treatment plan and is not an over-the-counter purchase. So <b>Resubmit</b> is pressed beside the line, and the system asks for the justification the payer will read. The line goes into this month's next draft batch, <span class="ltr">CLB-202612-GIG-02</span>, with its justification, and is submitted with it. The claim check does not count it as a duplicate of the first line: it is that line sent again, not a second claim for the same service.</p>
  <figure><img src="img/en/76-case2-resubmitted.png" alt=""><figcaption><span class="fn">Figure 75.</span>The rejected line once resubmitted: in the next draft batch, with the doctor's justification.</figcaption></figure>
  <p>That completes case two: an insured patient came to the clinic, had tests and an X-ray, the doctor reviewed the results, the patient returned for a follow-up with a prescription, the medicines were dispensed, the patient paid their share at the counter, both bills were closed, the insurer was claimed for its share and paid it, and what it rejected was resubmitted.</p>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>Accepted</dt><dd>6 lines · 57.072 KWD</dd>
    <dt>Rejected</dt><dd>paracetamol · code 96 · 0.641 KWD</dd>
    <dt>Payment</dt><dd>57.072 KWD · reference <span class="ltr">GIG-RA-202612-001</span></dd>
    <dt>Resubmitted</dt><dd>in batch <span class="ltr">CLB-202612-GIG-02</span> · 0.641 KWD</dd>
  </dl></aside>
'''
