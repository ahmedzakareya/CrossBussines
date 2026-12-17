ID = 'ch21'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الحادي والعشرون', 'CHAPTER TWENTY-ONE', 'Chapter 21'
AR_TITLE, EN_TITLE = 'الحالة الثانية: حصة المريض عند الشباك', 'Case two: the patient’s share at the counter'
AR_TOC, EN_TOC = 'الحالة الثانية: حصة المريض عند الشباك', 'Case two: the patient’s share'
AR_RUN, EN_RUN = 'الفصل الحادي والعشرون · حصة المريض', 'Chapter 21 · The patient’s share'
AR_PATH = 'الطريق: <b>المرضى والاستقبال ← مكتب الاستقبال</b>، ثم بطاقة المريض، ثم <b>التحصيل عند الشباك</b>'
EN_PATH = 'The way: <b>Patients &amp; front desk › Front desk</b>, the patient card, then <b>Collect at the counter</b>'
AR = '''
  <p class="open"><span class="w">المريض</span> مؤمَّن عليه، فكل بند في فاتورته يُقسَم بين شركة التأمين والمريض: يدفع المريض نسبة التحمل في عقده، وهي 10%، وما لا يغطيه العقد، وتُطالَب شركة التأمين بالباقي. والمستشفى يحصّل حصة المريض قبل الخدمة، كما يجري العمل في العيادات. لذلك جعلت رحلة المريض التحصيل عند الشباك قبل صرف الوصفة.</p>
  <p>وعلى المريض فاتورتان مفتوحتان: فاتورة الزيارة الأولى بالكشف والتحليلين والأشعة، وفاتورة زيارة المتابعة بالكشف. تُفتح بطاقته في <b>مكتب الاستقبال</b>، ويُضغط <b>التحصيل عند الشباك</b>، فتفتح نافذة فيها الإجمالي المستحق، ثم كل فاتورة مفتوحة بما بقي عليها، وأمامها المبلغ وطريقة الدفع: نقدي، أو بطاقة، أو تحويل، أو محفظة. ويمكن أن تُدفع كل فاتورة بطريقة.</p>
  <p>وقبل أي تحصيل يؤكد الموظف هوية المريض: الاسم وتاريخ الميلاد، أو رقم الملف. فإذا لم يؤكدها احمرّت خطوة الهوية وذُكر السبب، ولا يُحصَّل شيء. ثم يُضغط <b>التحصيل</b> أمام الفاتورة، ويسأل النظام: «تحصيل 4.085 د.ك بطاقة على الفاتورة BILL-000097؟». فيصدر إيصال مرقّم على وردية الصندوق المفتوحة، ويُرحَّل قيد متوازن: يُقيَّد المبلغ على النقدية أو على حساب البطاقات، ويُخصم من حساب المريض. وفي أسفل النافذة <b>عربون</b> لمبلغ يُدفع قبل الفاتورة، لإجراء أو تنويم.</p>
  <p>وبعد كل تحصيل تظهر نافذة الرحلة. فبعد الفاتورة الأولى بقيت «تحصيل المبلغ عند الشباك» لأن الفاتورة الثانية لم تُدفع. وبعد الثانية صارت الخطوة التالية <b>صرف الوصفة من الصيدلية</b>، وبعدها <b>إغلاق الزيارة وترحيل الفاتورة</b>.</p>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>هوية المريض</dt><dd>تأكدت من الاسم وتاريخ الميلاد</dd>
    <dt><span class="ltr">BILL-000097</span></dt><dd>4.085 د.ك · بطاقة · الإيصال <span class="ltr">RCPT-000014</span></dd>
    <dt><span class="ltr">BILL-000099</span></dt><dd>1.900 د.ك · نقدي · الإيصال <span class="ltr">RCPT-000015</span></dd>
  </dl></aside>
  <figure><img src="img/57-case2-pay-window.png" alt=""><figcaption><span class="fn">الشكل 56</span>التحصيل عند الشباك: تأكيد الهوية، والفاتورتان المفتوحتان وما بقي على كلٍّ منهما، وطريقة دفع لكل فاتورة، والعربون.</figcaption></figure>
  <figure><img src="img/58-case2-pay-journey.png" alt=""><figcaption><span class="fn">الشكل 57</span>رحلة المريض بعد تحصيل حصته كاملة: صرف الوصفة، ثم إغلاق الزيارة وترحيل الفاتورة.</figcaption></figure>
  <p>وتُظهر صفحة الفاتورة كيف قُسمت. ففاتورة الزيارة الأولى إجماليها 43.000 دينار، منها خصم العقد 2.150 لا يدفعه أي طرف، وحصة التأمين 36.765، وحصة المريض 4.085. وفي كل بند السعر والإجمالي وحصة التأمين وحصة المريض. فالكشف مثلًا عشرون دينارًا: على التأمين منها 17.100 وعلى المريض 1.900. وبعد التحصيل صار المتبقي على المريض صفرًا، وعُلِّمت الخطوة الثانية «تحصيل حصة المريض». وبقيت الثالثة: الإغلاق والترحيل. أما حصة التأمين فتُطالَب بها الشركة، وهي موضوع <span class="xref" data-ref="ch23">الفصل الثالث والعشرين</span>.</p>
  <figure><img src="img/59-case2-bill-split.png" alt=""><figcaption><span class="fn">الشكل 58</span>فاتورة الزيارة الأولى بعد التحصيل: الإجمالي، وحصة التأمين، وحصة المريض، والمتبقي صفر، وخصم العقد، وكل بند مقسومًا بين الجهتين.</figcaption></figure>
'''
EN = '''
  <p class="open"><span class="w">The</span> patient is insured, so every line of the bill is split between the insurer and the patient. The patient pays the contract's copay, ten per cent, and whatever the contract does not cover; the insurer is claimed for the rest. The hospital collects the patient's share before the service, as clinics do, which is why the patient's journey puts the counter before the pharmacy.</p>
  <p>The patient has two open bills: the first visit's, with the consultation, the two tests and the X-ray, and the follow-up visit's, with its consultation. The patient card is opened at the <b>Front desk</b> and <b>Collect at the counter</b> is pressed. The window shows the total due, then each open bill with what is left on it, an amount and a payment method: cash, card, transfer or wallet. Each bill can be paid a different way.</p>
  <p>Before any collection the receptionist confirms the patient's identity: the name and date of birth, or the file number. Unconfirmed, the identity step turns red and says why, and nothing is collected. Then <b>Collect payment</b> on the bill's row; the system asks: “Collect 4.085 KWD by card on bill BILL-000097?”. A numbered receipt is issued on the open cash shift, and a balanced entry is posted: cash or the card clearing account is debited, and the patient's account credited. At the foot of the window, <b>Deposit</b> takes money before a bill exists, for a procedure or an admission.</p>
  <p>After each collection the journey window shows. After the first bill, “Collect the payment at the counter” was still there, the second bill being unpaid. After the second, the next step became <b>Dispense the prescription</b>, followed by <b>Close the visit and post the bill</b>.</p>
  <aside class="values"><h4>The values used</h4><dl>
    <dt>Identity</dt><dd>confirmed by name and date of birth</dd>
    <dt>BILL-000097</dt><dd>4.085 KWD · card · receipt RCPT-000014</dd>
    <dt>BILL-000099</dt><dd>1.900 KWD · cash · receipt RCPT-000015</dd>
  </dl></aside>
  <figure><img src="img/en/57-case2-pay-window.png" alt=""><figcaption><span class="fn">Figure 56.</span>Collect at the counter: the identity check, the two open bills and what is left on each, a payment method per bill, and the deposit. (The Arabic screen: once paid, the window has nothing left to show.)</figcaption></figure>
  <figure><img src="img/en/58-case2-pay-journey.png" alt=""><figcaption><span class="fn">Figure 57.</span>The patient's journey once the share is collected in full: the prescription, then closing the visit and posting the bill. (The Arabic screen.)</figcaption></figure>
  <p>The bill's page shows how it was split. The first visit's bill totals 43.000 KWD: a contract discount of 2.150 that neither side pays, the insurer's share of 36.765, and the patient's share of 4.085. Each line shows its price, its total, the insurer's share and the patient's: the consultation, for one, is twenty dinars, 17.100 on the insurer and 1.900 on the patient. After the collection the patient balance due is zero and the second step, “Patient's share collected”, is ticked; the third, closed and posted, remains. The insurer's share is claimed from the insurer: chapter twenty-three.</p>
  <figure><img src="img/en/59-case2-bill-split.png" alt=""><figcaption><span class="fn">Figure 58.</span>The first visit's bill after the collection: the total, the insurer's share, the patient's share, nothing left due, the contract discount, and every line split between the two.</figcaption></figure>
'''
