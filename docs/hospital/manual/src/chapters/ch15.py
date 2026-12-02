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
  <p>ويُسجَّل رد شركة التأمين من <b>المالية والتأمين ← الموافقات والمطالبات</b>. أمام كل طلب زر <b class="ui">مراجعة واتخاذ القرار</b>، أو <b class="ui">التفاصيل</b> إذا كان الطلب قد رُدّ عليه. ويفتح الزر شباك <b class="ui">طلب موافقة مسبقة</b>، وفيه كل ما يقوم عليه الطلب: المريض وحساسيته، والوثيقة وشروطها، والخدمة ومبلغها، والزيارة التي طلبتها بطبيبها وشكواها وفحصها وخطتها وتشخيصاتها، ثم طلبات المريض الأخرى.</p>
  <p>وفي قسم <b class="ui">رد شركة التأمين</b> يُختار «وافقت شركة التأمين» أو «رفضت شركة التأمين». وفي الموافقة يُكتب رقمها، وفي الرفض سببه، ويُقال تحت الخانة ما ينقصها. ثم يسأل النظام: «تسجيل موافقة شركة التأمين على أشعة صدر للمريض سالم مبارك الرشيدي اختبار، برقم GIG-PA-77310؟». وبعد الحفظ يُغلق الشباك، وتصير حالة الطلب «موافَق» وتحتها المرجع، وتعود أشعة الصدر في مسار المريض خطوةً لقسم الأشعة.</p>
  <aside class="values"><h4>ما يُسجَّل</h4><dl>
    <dt>الرد</dt><dd>وافقت شركة التأمين</dd>
    <dt>رقم موافقة شركة التأمين</dt><dd class="ltr">GIG-PA-77310</dd>
  </dl></aside>
  <figure><img src="img/21-preauth-review.png" alt=""><figcaption><span class="fn">الشكل 20</span>طلب موافقة مسبقة بعد الرد: المريض والوثيقة والخدمة، والزيارة التي طلبتها، ورد شركة التأمين ومرجعه.</figcaption></figure>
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
  <p>The insurer's answer is recorded under <b>Finance &amp; insurance › Approvals &amp; claims</b>. Each request has the button <b class="ui">Review and decide</b>, or <b class="ui">Details</b> once it has been answered. The button opens the window <b class="ui">Prior approval request</b>, holding everything the request rests on: the patient and his allergies, the policy and its terms, the service and its amount, the visit that ordered it with its doctor, complaint, examination, plan and diagnoses, and the patient's other requests.</p>
  <p>In the section <b class="ui">The insurer's answer</b>, “The insurer approved” or “The insurer rejected” is chosen. An approval takes its reference and a rejection its reason, and a missing one is named under its field. The system then asks: “Record the insurer's approval of Chest X-ray for Salem Mubarak Alrashidi Test, reference GIG-PA-77310?” Once saved, the window closes, the request reads “Approved” with its reference, and the chest X-ray returns to the patient's journey as a radiology step.</p>
  <aside class="values"><h4>What is recorded</h4><dl>
    <dt>Answer</dt><dd>The insurer approved</dd>
    <dt>Approval reference</dt><dd>GIG-PA-77310</dd>
  </dl></aside>
  <figure><img src="img/en/21-preauth-review.png" alt=""><figcaption><span class="fn">Figure 20.</span>A prior approval request once answered: the patient, the policy and the service, the visit that ordered it, and the insurer's answer with its reference.</figcaption></figure>
'''
