ID = 'ch10'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل العاشر', 'CHAPTER TEN', 'Chapter 10'
AR_TITLE, EN_TITLE = 'التحصيل عند الشباك', 'Collecting the payment'
AR_TOC, EN_TOC = 'التحصيل عند الشباك', 'Collecting the payment'
AR_RUN, EN_RUN = 'الفصل العاشر · التحصيل', 'Chapter 10 · The payment'
AR_PATH = 'الطريق: زر <b>الخطوة التالية</b> في أي صفحة من صفحات الزيارة، أو <b>المرضى والاستقبال ← مكتب الاستقبال</b> ثم المريض'
EN_PATH = 'The way: the <b>Next step</b> button on any of the visit\'s pages, or <b>Patients &amp; front desk › Front desk</b>, then the patient'
NOTE = (('تُضاف الفصول التالية (التحصيل، وإغلاق الفاتورة، وبقية العيادات)', 'تُضاف الفصول التالية (إغلاق الفاتورة، وبقية العيادات)'),
        ('The chapters that follow (the payment, closing the bill,', 'The chapters that follow (closing the bill,'))
AR = '''
  <p class="open"><span class="w">بعد</span> الصرف لم يبقَ على المريض إلا أن يدفع. وزر <b class="ui">الخطوة التالية</b> في صفحة الروشتة يقول ذلك: «تحصيل المبلغ عند الشباك». فإذا ضُغط فتح مكتب الاستقبال على بطاقة المريض نفسه، وفيها الإجمالي المستحق وزر <b class="ui">التحصيل عند الشباك</b>.</p>
  <p>في نافذة التحصيل يكتب الموظف المبلغ ويختار طريقة الدفع، ثم يؤكد. يُصدر النظام إيصالًا مرقّمًا ويُسجّله على وردية الخزينة المفتوحة. ويُقيّد في الحسابات قيدًا متوازنًا: النقدية مدينة، وحساب المريض دائن. وتصير خانة <b class="ui">المتبقي على المريض</b> في الفاتورة صفرًا، وتتعلّم خطوتها الثانية «تحصيل حصة المريض».</p>
  <aside class="values"><h4>ما يُكتب</h4><dl>
    <dt>المبلغ</dt><dd class="ltr">92.750</dd>
    <dt>طريقة الدفع</dt><dd>نقدي</dd>
    <dt>الإيصال</dt><dd class="ltr">RCPT-000011</dd>
  </dl></aside>
  <p>ومريضنا يدفع على نفقته، فلا حصة فيها لشركة تأمين. ولو كان مؤمَّنًا لقسمت الفاتورة كل سطر بين حصة التأمين وحصة المريض، ولم يُحصَّل عند الشباك إلا حصة المريض.</p>
  <figure><img src="img/12-paid.png" alt=""><figcaption><span class="fn">الشكل 11</span>الفاتورة بعد التحصيل: المتبقي على المريض صفر، وسطورها الخمسة، والخطوة الأخيرة «مغلقة ومرحّلة» بانتظار الإغلاق.</figcaption></figure>
'''
EN = '''
  <p class="open"><span class="w">After</span> the dispense, all that is left for the patient is to pay. The <b class="ui">Next step</b> button on the prescription says so: “Collect the payment at the counter”. Pressed, it opens the front desk on this patient's card, with the amount due and a <b class="ui">Collect at the counter</b> button.</p>
  <p>In the payment window the receptionist types the amount, chooses how it is paid and confirms. The system issues a numbered receipt on the open cash shift, and posts a balanced entry to the accounts: cash is debited and the patient's account credited. The bill's <b class="ui">Due from the patient</b> becomes zero, and its second step, collecting the patient's share, is ticked.</p>
  <aside class="values"><h4>What to type</h4><dl>
    <dt>Amount</dt><dd>92.750</dd>
    <dt>Method</dt><dd>Cash</dd>
    <dt>Receipt</dt><dd>RCPT-000011</dd>
  </dl></aside>
  <p>This patient pays for himself, so no insurer has a share. Had he been insured, the bill would split every line between the insurer's share and the patient's, and only the patient's share would be collected at the counter.</p>
  <figure><img src="img/en/12-paid.png" alt=""><figcaption><span class="fn">Figure 11.</span>The bill after payment: nothing due from the patient, its five lines, and the last step, closed and posted, still to come.</figcaption></figure>
'''
