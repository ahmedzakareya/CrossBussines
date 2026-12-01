ID = 'ch11'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الحادي عشر', 'CHAPTER ELEVEN', 'Chapter 11'
AR_TITLE, EN_TITLE = 'إغلاق الزيارة وترحيل الفاتورة', 'Closing the visit and posting the bill'
AR_TOC, EN_TOC = 'إغلاق الزيارة وترحيل الفاتورة', 'Closing the visit and posting the bill'
AR_RUN, EN_RUN = 'الفصل الحادي عشر · الإغلاق والترحيل', 'Chapter 11 · Closing and posting'
AR_PATH = 'الطريق: فاتورة الزيارة، زر <b>إغلاق الزيارة وترحيل</b>'
EN_PATH = 'The way: the visit\'s bill, <b>Close the visit and post</b>'
NOTE = (('تُضاف الفصول التالية (إغلاق الفاتورة، وبقية العيادات) بعد أن تنجح خطواتها على النظام.', 'تُضاف حالات العيادات الأخرى بعد أن تنجح خطواتها على النظام.'),
        ('The chapters that follow (closing the bill, and the other clinics) join the book once their steps pass on the system.', "The other clinics' cases join the book once their steps pass on the system."))
AR = '''
  <p class="open"><span class="w">آخر</span> محطة في الرحلة لا يراها المريض، فهو قد غادر بعد أن دفع. تُغلق الفاتورة المدفوعة بالكامل وتُرحَّل إلى الحسابات من زر <b class="ui">إغلاق الزيارة وترحيل</b> في أعلاها، بعد رسالة تأكيد.</p>
  <p>وعند الإغلاق يُقيَّد الإيراد: يُقفل حساب ذمم المرضى بما حُصّل، ويُوزَّع المبلغ على حسابات الإيراد بحسب نوع كل خدمة. فالكشف والإجراءات والدواء إلى إيراد المستشفى، والتحليل إلى إيراد المختبر والأشعة. والقيد متوازن، مدينه ودائنه سواء. وبعد الإغلاق لا تُضاف إلى الفاتورة سطور ولا تُحذف منها، وما يُكتشف لاحقًا يُصحَّح بإشعار دائن له قيده العكسي.</p>
  <aside class="values"><h4>قيد الإغلاق</h4><dl>
    <dt>ذمم المرضى (مدين)</dt><dd class="ltr">92.750</dd>
    <dt>إيراد المستشفى (دائن)</dt><dd class="ltr">84.750</dd>
    <dt>إيراد المختبر والأشعة (دائن)</dt><dd class="ltr">8.000</dd>
  </dl></aside>
  <p>وتعرض نافذة مسار المريض بعد ذلك عبارة «اكتملت رحلة المريض: لا شيء ينتظر». ويختفي زر الخطوة التالية من صفحات الزيارة. وبهذا تنتهي الحالة الأولى: مريض سكري دخل من الاستقبال، وكشفت عليه طبيبة العيون، وأُخذت عينته في المختبر، وراجع الصيدلي روشتته فأمسك حساسيته، ثم صُرف دواؤه، ودفع، وأُغلقت زيارته في الحسابات.</p>
  <figure><img src="img/13-closed.png" alt=""><figcaption><span class="fn">الشكل 12</span>الفاتورة مغلقة ومرحّلة: خطواتها الثلاث وقد تمّت، ولا شيء متبقٍّ على المريض.</figcaption></figure>
'''
EN = '''
  <p class="open"><span class="w">The</span> last stop of the journey is one the patient never sees, since he left once he had paid. A bill paid in full is closed and posted to the accounts with <b class="ui">Close the visit and post</b> at its top, after a confirmation.</p>
  <p>Closing posts the revenue. The patient receivables account is cleared by what was collected, and the amount is spread over the revenue accounts by the kind of each service: the consultation, the procedures and the medicine to hospital revenue, the test to lab and imaging revenue. The entry balances, debit against credit. Once closed, no line is added to the bill or taken from it; anything found later is corrected by a credit note with its own reversing entry.</p>
  <aside class="values"><h4>The closing entry</h4><dl>
    <dt>Patient receivables (debit)</dt><dd>92.750</dd>
    <dt>Hospital revenue (credit)</dt><dd>84.750</dd>
    <dt>Lab &amp; imaging revenue (credit)</dt><dd>8.000</dd>
  </dl></aside>
  <p>The patient's way then says “The patient's journey is complete: nothing is waiting”, and the Next step button leaves the visit's pages. That ends case one. A diabetic patient came in at the front desk and was seen by the eye doctor. His sample was taken in the laboratory. The pharmacist reviewed his prescription and caught his allergy. His medicine was dispensed, he paid, and his visit was closed in the accounts.</p>
  <figure><img src="img/en/13-closed.png" alt=""><figcaption><span class="fn">Figure 12.</span>The bill closed and posted: its three steps done, nothing due from the patient.</figcaption></figure>
'''
