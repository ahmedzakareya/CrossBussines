ID = 'ch23'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الثالث والعشرون', 'CHAPTER TWENTY-THREE', 'Chapter 23'
AR_TITLE, EN_TITLE = 'الحالة الثانية: إغلاق الفواتير ومطالبة التأمين', 'Case two: closing the bills and claiming from the insurer'
AR_TOC, EN_TOC = 'الحالة الثانية: الإغلاق والمطالبة', 'Case two: closing and claiming'
AR_RUN, EN_RUN = 'الفصل الثالث والعشرون · الإغلاق والمطالبة', 'Chapter 23 · Closing and claiming'
AR_PATH = 'الطريق: <b>المرضى والاستقبال ← مكتب الاستقبال</b> للتحصيل، ثم <b>المالية والتأمين ← الفوترة والخزينة</b> للإغلاق، ثم <b>المالية والتأمين ← الموافقات والمطالبات</b> للمطالبة'
EN_PATH = 'The way: <b>Patients &amp; front desk › Front desk</b> to collect, <b>Finance &amp; insurance › Billing &amp; cashier</b> to close, then <b>Finance &amp; insurance › Approvals &amp; claims</b> to claim'
AR = '''
  <p class="open"><span class="w">أضاف</span> صرف الدواء على فاتورة زيارة المتابعة حصة جديدة للمريض قدرها 0.428 دينار، فأعادته رحلته إلى الشباك. وفي هذا الفصل تُحصَّل هذه الحصة، ثم تُغلق الفاتورتان وتُرحَّلان إلى الأستاذ العام، ثم يُطالَب التأمين بحصته منهما في دفعة الشهر.</p>
  <h3>تحصيل حصة المريض من الدواء</h3>
  <p>تُفتح بطاقة المريض في <b>مكتب الاستقبال</b>، ويُضغط <b>التحصيل عند الشباك</b> كما في <span class="xref" data-ref="ch21">الفصل الحادي والعشرين</span>. وفي النافذة هذه المرة فاتورة واحدة بقي عليها شيء: <span class="ltr">BILL-000099</span>، وقد دُفع منها 1.900 من قبل، وبقي 0.428. ويؤكد الموظف هوية المريض، ويختار «نقدي»، ويضغط <b>التحصيل</b>، فيسأل النظام: «تحصيل 0.428 د.ك نقدي على الفاتورة BILL-000099؟». فيصدر الإيصال <span class="ltr">RCPT-000016</span>، ويُرحَّل قيده: يُقيَّد المبلغ على النقدية، ويُخصم من حساب المريض. وتصير الخطوة التالية في الرحلة <b>إغلاق الزيارة وترحيل الفاتورة</b>.</p>
  <figure><img src="img/65-case2-pay-medicines.png" alt=""><figcaption><span class="fn">الشكل 64</span>التحصيل عند الشباك بعد الصرف: بقيت على فاتورة المتابعة حصة المريض من الدواء وحدها، 0.428 دينار.</figcaption></figure>
  <h3>إغلاق الفاتورتين وترحيلهما</h3>
  <p>من <b>المالية والتأمين ← الفوترة والخزينة</b> تُفتح الفاتورة، ويُضغط <b>إغلاق الزيارة وترحيل</b>. ولا يقبل النظام الإغلاق إلا إذا وُقّعت الزيارة، وإذا كانت الفاتورة فاتورة تنويم فلا بد أن يكون المريض قد خرج. ثم يسأل: «إغلاق الفاتورة وترحيلها للأستاذ العام؟ لا يمكن تعديلها بعد ذلك.» فإذا أُكّد الإغلاق:</p>
  <ul>
    <li>ثُبّت تقسيم الفاتورة بين التأمين والمريض كما هو يوم الإغلاق، فلا يتغير إن تغيّر العقد أو الوثيقة بعد ذلك، وبهذا التقسيم نفسه تُطالَب الجهة الدافعة.</li>
    <li>رُحّل قيد الفاتورة: يُقيَّد على حساب ذمم المرضى حصة المريض، وعلى حساب ذمم شركات التأمين حصة التأمين، ويُسجَّل الإيراد في حسابات الإيراد بعد خصم العقد. ففاتورة الزيارة الأولى: ذمم المرضى 4.085، وذمم شركات التأمين 36.765، وإيرادات المستشفى 19.000، وإيرادات المختبر والأشعة 21.850. ولأن المريض دفع حصته قبل الإغلاق، يقابل إيصالُه ما قُيِّد عليه، فلا يبقى عليه شيء.</li>
    <li>صارت الفاتورة «مغلقة ومرحّلة»، واكتملت خطواتها الثلاث: فُتحت الفاتورة، وحُصّلت حصة المريض، وأُغلقت ورُحّلت.</li>
  </ul>
  <p>وللمريض فاتورتان، فبعد إغلاق الأولى بقيت الخطوة التالية في رحلته «إغلاق الزيارة وترحيل الفاتورة» للفاتورة الثانية. فلما أُغلقت الثانية قالت الرحلة: «اكتمل مسار المريض: لا توجد خطوات متبقية.»</p>
  <figure><img src="img/66-case2-bill-closed.png" alt=""><figcaption><span class="fn">الشكل 65</span>فاتورة المتابعة بعد إغلاقها: مغلقة ومرحّلة، والمتبقي على المريض صفر، وقد ثُبّت تقسيمها بين التأمين والمريض.</figcaption></figure>
  <figure><img src="img/67-case2-journey-done.png" alt=""><figcaption><span class="fn">الشكل 66</span>بعد إغلاق الفاتورة الثانية: اكتمل مسار المريض، ولا خطوات متبقية.</figcaption></figure>
  <h3>المطالبة: دفعة الشهر</h3>
  <p>لا يُطالَب التأمين فاتورةً فاتورة، بل في دفعة شهرية لكل جهة دافعة. فمن <b>المالية والتأمين ← الموافقات والمطالبات</b> يُضغط <b>إنشاء دفعة الشهر</b>، وتُختار الجهة والشهر. فيجمع النظام فواتير ذلك الشهر المغلقة لمرضى تلك الجهة، التي لم يُطالَب بها بعد، في مسودة دفعة. وفي حالتنا: مجموعة الخليج للتأمين، وشهر ديسمبر 2026، فجُمعت فاتورتا المريض في الدفعة <span class="ltr">CLB-202612-GIG-01</span>.</p>
  <figure><img src="img/68-case2-build-batch.png" alt=""><figcaption><span class="fn">الشكل 67</span>إنشاء دفعة الشهر: الجهة الدافعة والشهر.</figcaption></figure>
  <p>وفي صفحة الدفعة مطالبة لكل فاتورة مغلقة، فيها رقم عضوية المريض، وإجمالي الفاتورة، وحصة المريض، وحصة الجهة، ثم كل بند بمبلغه بعد خصم العقد والمطالَب به منه. وفوق المطالبات <b>فحص المطالبات</b>: يتحقق من أن لكل مطالبة موافقاتها المسبقة إن لزمت، وتغطيتها، ورقم المؤمَّن عليه، والأكواد، والتشخيص. فإن وجد خطأ ذكره ومنع الرفع، وإلا قال: «لا شيء يمنع رفع هذه الدفعة». ويمكن <b>تعليق</b> مطالبة لتخرج من الدفعة وتعود مع الدفعة التالية.</p>
  <figure><img src="img/69-case2-batch-draft.png" alt=""><figcaption><span class="fn">الشكل 68</span>مسودة الدفعة: مطالبتان بمبلغ 57.713 دينار، وفحص المطالبات لا يجد ما يمنع الرفع، وبنود الفاتورة الأولى بالمطالَب به من كل بند.</figcaption></figure>
  <p>ثم يُضغط <b>رفع الدفعة</b>، فيسأل النظام: «رفع CLB-202612-GIG-01 إلى مجموعة الخليج للتأمين؟ 2 مطالبة بمبلغ 57.713 د.ك؛ لن يمكن تعديل الدفعة بعد ذلك.» وبعد الرفع تصير الدفعة «مرفوعة»، وتظهر فيها:</p>
  <ul>
    <li><b>ملف المطالبات (FHIR)</b> و<b>كشف المطالبات (Excel)</b> وملف CSV، لإرسالها إلى الجهة بالصيغة التي تقبلها.</li>
    <li><b>تحميل رد الجهة الضامنة</b>، لقبول البنود أو رفضها كما جاء في ردها.</li>
    <li><b>تسجيل سداد الجهة</b>، وقسم <b>حساب الجهة الدافعة</b> بما بقي عليها: 57.713 دينار حتى يصل ردها وسدادها.</li>
  </ul>
  <figure><img src="img/70-case2-batch-submitted.png" alt=""><figcaption><span class="fn">الشكل 69</span>الدفعة بعد رفعها: ملفات المطالبات، وتحميل رد الجهة، وتسجيل سدادها، وحساب الجهة الدافعة بالمتبقي عليها.</figcaption></figure>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>التحصيل</dt><dd>0.428 د.ك · نقدي · الإيصال <span class="ltr">RCPT-000016</span></dd>
    <dt><span class="ltr">BILL-000097</span></dt><dd>مغلقة ومرحّلة · التأمين 36.765 · المريض 4.085</dd>
    <dt><span class="ltr">BILL-000099</span></dt><dd>مغلقة ومرحّلة · التأمين 20.948 · المريض 2.328</dd>
    <dt>الدفعة</dt><dd><span class="ltr">CLB-202612-GIG-01</span> · مجموعة الخليج للتأمين · ديسمبر 2026</dd>
    <dt>المطالَب به</dt><dd>مطالبتان · 57.713 د.ك</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">Dispensing</span> the medicines put a new patient share of 0.428 KWD on the follow-up visit's bill, so the patient's journey sent them back to the counter. In this chapter that share is collected, both bills are closed and posted to the general ledger, and the insurer is claimed for its share of both in the month's batch.</p>
  <h3>Collecting the patient's share of the medicines</h3>
  <p>The patient's card is opened in the <b>Front desk</b> and <b>Collect at the counter</b> pressed, as in <span class="xref" data-ref="ch21">Chapter 21</span>. This time the window has one bill with something left on it: <span class="ltr">BILL-000099</span>, with 1.900 already paid and 0.428 left. The clerk confirms the patient's identity, picks Cash and presses <b>Collect</b>; the system asks: "Collect 0.428 KWD Cash on bill BILL-000099?". Receipt <span class="ltr">RCPT-000016</span> is issued and its entry posted: cash is debited and the patient's account credited. The journey's next step becomes <b>Close the visit and post the bill</b>.</p>
  <figure><img src="img/en/65-case2-pay-medicines.png" alt=""><figcaption><span class="fn">Figure 64.</span>Collecting at the counter after dispensing: only the patient's share of the medicines is left on the follow-up bill, 0.428 KWD. (The Arabic screen: once paid, the window has nothing left to show.)</figcaption></figure>
  <h3>Closing and posting the two bills</h3>
  <p>From <b>Finance &amp; insurance › Billing &amp; cashier</b> the bill is opened and <b>Close the visit &amp; post</b> pressed. The system closes a bill only once its visit is signed, and a stay's bill only once the patient is discharged. It asks: "Close the bill and post it to the general ledger? It cannot change afterwards." Once confirmed:</p>
  <ul>
    <li>the bill's split between the insurer and the patient is frozen as it stands on the closing day, so a later change to the contract or the policy does not move it, and the payer is claimed by exactly this split;</li>
    <li>the bill's entry posts: the patient's share is debited to patient receivables, the insurer's share to insurer receivables, and the revenue, net of the contract discount, is credited to the revenue accounts. For the first visit's bill: patient receivables 4.085, insurer receivables 36.765, hospital revenue 19.000, laboratory and radiology revenue 21.850. The patient paid their share before the close, so their receipt meets what was debited to them and nothing is left;</li>
    <li>the bill becomes "Closed and posted", and its three steps are complete: bill opened, patient's share collected, closed and posted.</li>
  </ul>
  <p>The patient has two bills, so after the first was closed the journey's next step stayed "Close the visit and post the bill", for the second. Once the second was closed, the journey said: "The patient's journey is complete: nothing is waiting."</p>
  <figure><img src="img/en/66-case2-bill-closed.png" alt=""><figcaption><span class="fn">Figure 65.</span>The follow-up bill once closed: closed and posted, nothing left on the patient, and its split between the insurer and the patient frozen.</figcaption></figure>
  <figure><img src="img/en/67-case2-journey-done.png" alt=""><figcaption><span class="fn">Figure 66.</span>After the second bill closes: the patient's journey is complete, with nothing waiting. (The Arabic screen.)</figcaption></figure>
  <h3>The claim: the month's batch</h3>
  <p>The insurer is not claimed bill by bill but in a monthly batch per payer. From <b>Finance &amp; insurance › Approvals &amp; claims</b>, <b>Build month batch</b> is pressed and the payer and month chosen. The system gathers that month's closed bills of the payer's covered patients, not claimed yet, into a draft batch. Here: Gulf Insurance Group, December 2026, so the patient's two bills went into batch <span class="ltr">CLB-202612-GIG-01</span>.</p>
  <figure><img src="img/en/68-case2-build-batch.png" alt=""><figcaption><span class="fn">Figure 67.</span>Build month batch: the payer and the month.</figcaption></figure>
  <p>The batch page has one claim per closed bill: the patient's membership number, the bill's total, the patient's share and the payer's share, then each line with its amount after the contract discount and what is claimed for it. Above the claims is the <b>Claim check</b>. It verifies that each claim has its prior approvals where needed, its coverage, the insured's number, the codes and the diagnosis. An error is named and stops the submission; otherwise it reads "Claim check: nothing stops this batch". A claim can be <b>held</b>: it leaves the batch and returns with the next build.</p>
  <figure><img src="img/en/69-case2-batch-draft.png" alt=""><figcaption><span class="fn">Figure 68.</span>The draft batch: two claims for 57.713 KWD, the claim check finding nothing to stop the submission, and the first bill's lines with what is claimed for each. (The Arabic screen: the batch is submitted now.)</figcaption></figure>
  <p>Then <b>Submit batch</b> is pressed, and the system asks: "Submit CLB-202612-GIG-01 to Gulf Insurance Group? 2 claims for 57.713 KWD; the batch can no longer change." Once submitted, the batch becomes "Submitted" and shows:</p>
  <ul>
    <li><b>Claims file (FHIR)</b>, <b>Claim sheet (Excel)</b> and a CSV file, to send to the payer in the format it accepts;</li>
    <li><b>Load the payer's answer</b>, to accept or reject lines as its answer says;</li>
    <li><b>Record payer payment</b>, and the <b>Payer ledger</b> with what is left on the payer: 57.713 KWD until its answer and payment arrive.</li>
  </ul>
  <figure><img src="img/en/70-case2-batch-submitted.png" alt=""><figcaption><span class="fn">Figure 69.</span>The batch once submitted: the claim files, loading the payer's answer, recording its payment, and the payer ledger with what is left on it.</figcaption></figure>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>Collection</dt><dd>0.428 KWD · Cash · receipt <span class="ltr">RCPT-000016</span></dd>
    <dt><span class="ltr">BILL-000097</span></dt><dd>closed and posted · insurer 36.765 · patient 4.085</dd>
    <dt><span class="ltr">BILL-000099</span></dt><dd>closed and posted · insurer 20.948 · patient 2.328</dd>
    <dt>Batch</dt><dd><span class="ltr">CLB-202612-GIG-01</span> · Gulf Insurance Group · December 2026</dd>
    <dt>Claimed</dt><dd>2 claims · 57.713 KWD</dd>
  </dl></aside>
'''
