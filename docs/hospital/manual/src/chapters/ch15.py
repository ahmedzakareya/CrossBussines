ID = 'ch15'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الخامس عشر', 'CHAPTER FIFTEEN', 'Chapter 15'
AR_TITLE, EN_TITLE = 'الحالة الثانية: الموافقة المسبقة على الأشعة', 'Case two: prior approval for the X-ray'
AR_TOC, EN_TOC = 'الحالة الثانية: الموافقة المسبقة', 'Case two: prior approval'
AR_RUN, EN_RUN = 'الفصل الخامس عشر · الموافقة المسبقة', 'Chapter 15 · Prior approval'
AR_PATH = 'الطريق: <b>المرضى والاستقبال ← مكتب الاستقبال</b>، ثم <b>التأمين لهذه الزيارة</b> في بطاقة المريض'
EN_PATH = 'The way: <b>Patients &amp; front desk › Front desk</b>, then <b>Insurance for this visit</b> on the patient card'
AR = '''
  <p class="open"><span class="w">تُطلب</span> موافقة شركة التأمين من الشباك نفسه الذي سُجّل فيه التحقق. ففي قسم <b class="ui">خدمات الزيارة</b> تظهر كل خدمة في الزيارة بسعرها: رسم الكشف، والتحليلان، وأشعة الصدر. وفي عمود <b class="ui">الموافقة المسبقة</b> يُكتب «غير مطلوب» للخدمة التي لا يشترط العقد موافقة عليها. أما أشعة الصدر فأمامها زر <b class="ui">طلب الموافقة</b>.</p>
  <p>يُضغط الزر، ويسأل النظام: «طلب موافقة شركة التأمين على أشعة صدر؟». وبعد الموافقة يأخذ الطلب رقمًا من سلسلة <span class="ltr">PA</span>، وتصير حالته <b class="ui">بانتظار الرد</b>. وتقول الخطوة التالية في أعلى الشباك إن الزيارة تنتظر رد شركة التأمين على أشعة الصدر.</p>
  <aside class="values"><h4>ما سُجّل</h4><dl>
    <dt>رقم الطلب</dt><dd class="ltr">PA-000011</dd>
    <dt>الخدمة · المبلغ</dt><dd>أشعة صدر · <span class="ltr">12.000</span> د.ك</dd>
    <dt>الحالة</dt><dd>بانتظار الرد</dd>
  </dl></aside>
  <figure class="tall"><img src="img/20-preauth-asked.png" alt=""><figcaption><span class="fn">الشكل 19</span>التأمين لهذه الزيارة بعد طلب الموافقة: أشعة الصدر بانتظار رد شركة التأمين.</figcaption></figure>
'''
EN = '''
  <p class="open"><span class="w">The</span> insurer's approval is asked from the same window where the verification was recorded. Its section <b class="ui">The visit's services</b> lists every service of the visit with its price: the consultation fee, the two tests and the chest X-ray. The column <b class="ui">Prior approval</b> reads “not needed” where the contract asks for no approval, and the chest X-ray has the button <b class="ui">Request approval</b>.</p>
  <p>The button is pressed and the system asks: “Ask the insurer to approve Chest X-ray?” Once confirmed, the request takes a number in the PA series and its status becomes <b class="ui">Pending</b>. The next step at the top of the window says the visit awaits the insurer's answer on the chest X-ray.</p>
  <aside class="values"><h4>What was recorded</h4><dl>
    <dt>Request no.</dt><dd>PA-000011</dd>
    <dt>Service · amount</dt><dd>Chest X-ray · 12.000 KWD</dd>
    <dt>Status</dt><dd>Pending</dd>
  </dl></aside>
  <figure class="tall"><img src="img/en/20-preauth-asked.png" alt=""><figcaption><span class="fn">Figure 19.</span>Insurance for this visit after the request: the chest X-ray awaits the insurer's answer.</figcaption></figure>
'''
