ID = 'ch14'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الرابع عشر', 'CHAPTER FOURTEEN', 'Chapter 14'
AR_TITLE, EN_TITLE = 'الحالة الثانية: كشف الباطنة، وطلبات مريض مؤمَّن', 'Case two: the internal medicine consultation, and an insured patient\'s orders'
AR_TOC, EN_TOC = 'الحالة الثانية: كشف الباطنة', 'Case two: the internal medicine consultation'
AR_RUN, EN_RUN = 'الفصل الرابع عشر · كشف الباطنة', 'Chapter 14 · Internal medicine'
AR_PATH = 'الطريق: <b>العيادات ← قائمة الطبيب</b>، ثم اسم المريض'
EN_PATH = 'The way: <b>Clinics › Doctor worklist</b>, then the patient\'s name'
AR = '''
  <p class="open"><span class="w">يكشف</span> طبيب الباطنة على المريض كما كشفت طبيبة العيون في الحالة الأولى، وبأقسام الصفحة نفسها. وللعلامات الحيوية خاناتها الخاصة في التوثيق السريري: الضغط والنبض والحرارة وتشبع الأكسجين. فلا تُكتب في نص الفحص.</p>
  <aside class="values"><h4>ما يُكتب</h4><dl>
    <dt>الشكوى الرئيسية</dt><dd>كحة وحرارة وضيق في التنفس منذ 4 أيام</dd>
    <dt>التاريخ المرضي</dt><dd>مريض ارتفاع ضغط الدم منذ 6 سنوات، منتظم على العلاج. بدأت الكحة ببلغم أصفر، ثم حرارة حتى <span class="ltr">38.9</span>، وضيق تنفس عند المجهود. لا يدخن.</dd>
    <dt>الفحص السريري</dt><dd>خراخر بقاعدة الرئة اليمنى</dd>
    <dt>التشخيص</dt><dd><span class="ltr">J18.9</span> (رئيسي) · <span class="ltr">I10</span></dd>
    <dt>الخطة</dt><dd>أشعة صدر وتحاليل، ثم تقرير التنويم حسب النتائج وتشبع الأكسجين.</dd>
    <dt>الطلبات</dt><dd>صورة دم كاملة · بروتين سي التفاعلي · أشعة صدر</dd>
  </dl></aside>
  <p>ولأن التحقق من تأمين الزيارة سُجّل عند الاستقبال، يكتب عمود <b class="ui">التغطية</b> في جدول الطلبات اسم شركة التأمين أمام كل طلب. وأمام أشعة الصدر شارة <b class="ui">الموافقة المسبقة</b>، لأن عقد مجموعة الخليج يشترط موافقتها قبل الأشعة. أما الزيارة غير المؤمَّنة فيُكتب فيها «نقدي».</p>
  <figure><img src="img/18-consult-im.png" alt=""><figcaption><span class="fn">الشكل 17</span>كشف الباطنة بعد التوقيع: التوثيق والتشخيصان، والطلبات وتغطيتها، وفي الأعلى زر الخطوة التالية.</figcaption></figure>
  <p>وعند التوقيع تتحول الطلبات إلى أوامر في المختبر وفي الأشعة، وتُضاف إلى فاتورة الزيارة. ثم يعرض شباك المسار الخطوات المفتوحة بترتيبها. وأشعة الصدر لا تظهر فيه خطوةً للأشعة قبل أن تُطلب موافقة شركة التأمين، بل تظهر مكانها خطوة <b class="ui">طلب موافقة شركة التأمين</b> عند الاستقبال. فإذا طُلبت الموافقة صارت الخطوة <b class="ui">انتظار رد شركة التأمين</b>، وإذا جاء الرد عادت أشعة الصدر إلى قسم الأشعة.</p>
  <p>والضغط على <b class="ui">ابقَ هنا</b> يُبقي الطبيب على صفحة الكشف، وفي أعلاها زر الخطوة التالية للمريض.</p>
  <figure class="tall"><img src="img/19-journey-preauth.png" alt=""><figcaption><span class="fn">الشكل 18</span>شباك المسار بعد توقيع كشف الباطنة: سحب العينة أولًا، ثم طلب موافقة شركة التأمين على الأشعة، ثم التحصيل.</figcaption></figure>
'''
EN = '''
  <p class="open"><span class="w">The</span> internist examines the patient as the ophthalmologist did in case one, through the same sections of the page. The vital signs have fields of their own in the clinical documentation: blood pressure, pulse, temperature and oxygen saturation. They are not typed into the examination text.</p>
  <aside class="values"><h4>What to type</h4><dl>
    <dt>Chief complaint</dt><dd><span dir="rtl">كحة وحرارة وضيق في التنفس منذ 4 أيام</span></dd>
    <dt>History</dt><dd>Hypertensive for six years, on regular treatment. A cough with yellow sputum, then fever up to 38.9 and breathlessness on effort. Non-smoker.</dd>
    <dt>Examination</dt><dd>Crackles at the right lung base</dd>
    <dt>Diagnosis</dt><dd>J18.9 (primary) · I10</dd>
    <dt>Plan</dt><dd>Chest X-ray and tests, then a decision on admission by the results and the oxygen saturation.</dd>
    <dt>Orders</dt><dd>Complete blood count · C-reactive protein · Chest X-ray</dd>
  </dl></aside>
  <p>Because the visit's insurance was verified at the front desk, the <b class="ui">Coverage</b> column of the orders table names the insurer against each order. The chest X-ray also carries the badge <b class="ui">Prior approval</b>, since the Gulf Insurance contract asks for the insurer's approval before imaging. A visit with no insurance reads “Cash”.</p>
  <figure><img src="img/en/18-consult-im.png" alt=""><figcaption><span class="fn">Figure 17.</span>The internal medicine consultation after signing: the notes and the two diagnoses, the orders and their cover, and the next-step button at the top.</figcaption></figure>
  <p>On signing, the orders become laboratory and radiology orders and join the visit's bill. The journey window then lists the open steps in order. The chest X-ray does not appear as an imaging step before the insurer's approval is asked; in its place is <b class="ui">Ask the insurer's approval</b> at the front desk. Once asked, the step reads <b class="ui">Await the insurer's answer</b>, and when the answer comes the X-ray returns to radiology.</p>
  <p><b class="ui">Stay here</b> keeps the doctor on the consultation page, with the patient's next step as a button at its top.</p>
  <figure class="tall"><img src="img/en/19-journey-preauth.png" alt=""><figcaption><span class="fn">Figure 18.</span>The journey window after the internal medicine consultation is signed: the sample first, then the insurer's approval for the X-ray, then the payment.</figcaption></figure>
'''
